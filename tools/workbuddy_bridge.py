"""兜学姐的本机 WorkBuddy 事件桥。仅保存事件元数据，不输出审批决定。"""
from __future__ import annotations

import argparse
from contextlib import contextmanager
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import sys
import time
import uuid

EVENTS = {
    "SessionStart", "SessionEnd", "UserPromptSubmit", "PreToolUse",
    "PostToolUse", "PostToolUseFailure", "Notification", "PermissionRequest",
    "PermissionDenied", "Stop", "StopFailure", "FinalStop",
}
ACTIVE_STATES = {"thinking", "working", "waiting_user"}
STALE_SECONDS = 120
MAX_PAYLOAD_BYTES = 4 * 1024 * 1024
DEFAULT_STATE_DIR = Path(__file__).resolve().parents[1] / "state"


def utc_now() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


def digest(value: str) -> str:
    return hashlib.sha256(value.encode("utf-8")).hexdigest()[:20]


def safe_identifier(value: object) -> str | None:
    if isinstance(value, str) and re.fullmatch(r"[A-Za-z0-9_.-]{1,100}", value):
        return value
    return None


def read_json(path: Path, default: object) -> object:
    try:
        return json.loads(path.read_text(encoding="utf-8-sig"))
    except (OSError, ValueError, UnicodeError):
        return default


def write_atomic(path: Path, value: object) -> None:
    temporary = path.with_name("." + path.name + "." + uuid.uuid4().hex + ".tmp")
    try:
        with temporary.open("x", encoding="utf-8", newline="\n") as handle:
            json.dump(value, handle, ensure_ascii=False, indent=2)
            handle.write("\n")
        for attempt in range(8):
            try:
                os.replace(temporary, path)
                break
            except PermissionError:
                if attempt == 7:
                    raise
                time.sleep(0.015)
    finally:
        try:
            temporary.unlink(missing_ok=True)
        except OSError:
            pass


@contextmanager
def state_lock(directory: Path):
    """并行工具事件共享一个短锁；争用过长时静默放弃，不阻塞 WorkBuddy。"""
    import msvcrt

    directory.mkdir(parents=True, exist_ok=True)
    with (directory / ".bridge.lock").open("a+b") as handle:
        if handle.tell() == 0:
            handle.write(b"\0")
            handle.flush()
        deadline = time.monotonic() + 0.75
        while True:
            try:
                handle.seek(0)
                msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
                break
            except OSError:
                if time.monotonic() >= deadline:
                    raise TimeoutError("bridge lock")
                time.sleep(0.015)
        try:
            yield
        finally:
            handle.seek(0)
            msvcrt.locking(handle.fileno(), msvcrt.LK_UNLCK, 1)


def new_session(now: str, now_epoch: float) -> dict:
    return {"state": "idle", "message": "等你开始新的任务", "updatedAt": now,
            "updatedEpoch": now_epoch, "active": False, "tools": [], "anonymousTools": 0}


def update_session(previous: dict, event: str, payload: dict, now: str, now_epoch: float) -> dict:
    session = dict(previous)
    session.update(updatedAt=now, updatedEpoch=now_epoch, event=event)
    tools = list(session.get("tools", []))
    anonymous = max(0, int(session.get("anonymousTools", 0)))
    tool_id = payload.get("tool_use_id") or payload.get("call_id")
    tool_key = digest(str(tool_id)) if isinstance(tool_id, (str, int)) else None

    if event == "SessionStart":
        session.update(state="idle", message="已接入 WorkBuddy，等你开工", active=False)
        tools, anonymous = [], 0
    elif event == "UserPromptSubmit":
        session.update(state="thinking", message="收到啦，陪你一起想", active=True)
        tools, anonymous = [], 0
    elif event == "PreToolUse":
        if tool_key:
            if tool_key not in tools:
                tools.append(tool_key)
        else:
            anonymous += 1
        session.update(state="working", message="正在使用工具，陪你忙一会儿", active=True)
    elif event in {"PostToolUse", "PostToolUseFailure"}:
        if tool_key:
            tools = [item for item in tools if item != tool_key]
        else:
            anonymous = max(0, anonymous - 1)
        still_working = bool(tools or anonymous)
        if event == "PostToolUseFailure":
            message = "刚才的工具出了点问题，等后续处理"
        else:
            message = "工具已返回，继续处理中"
        session.update(state="working" if still_working else "thinking", message=message, active=True)
    elif event == "PermissionRequest":
        session.update(state="waiting_user", message="需要你在 WorkBuddy 中处理授权", active=True)
    elif event == "PermissionDenied":
        session.update(state="thinking", message="这次工具授权未通过，等待后续处理", active=True)
    elif event == "Notification":
        if payload.get("notification_type") in {"permission_prompt", "elicitation_dialog", "agent_needs_input"}:
            session.update(state="waiting_user", message="WorkBuddy 正在等你的回应", active=True)
        elif payload.get("notification_type") == "idle_prompt":
            session.update(state="idle", message="我在这里，随时陪你开工", active=False)
            tools, anonymous = [], 0
        else:
            session["message"] = "收到一条 WorkBuddy 通知"
    elif event in {"Stop", "FinalStop"}:
        # Stop 只代表本轮回复结束，不是成功验收。
        session.update(state="responded", message="回复结束啦，去看看结果吧", active=False)
        tools, anonymous = [], 0
    elif event == "StopFailure":
        session.update(state="error", message="这轮回复出现异常，请看 WorkBuddy", active=False)
        tools, anonymous = [], 0
    elif event == "SessionEnd":
        session.update(state="idle", message="会话已结束，等你下次来", active=False)
        tools, anonymous = [], 0
    session.update(tools=tools, anonymousTools=anonymous)
    return session


def apply_event(state_dir: Path, event: str, payload: dict, source: str = "workbuddy-hook",
                now: str | None = None, now_epoch: float | None = None) -> dict:
    if event not in EVENTS or source not in {"workbuddy-hook", "self-test"}:
        raise ValueError("unsupported event or source")
    now, now_epoch = now or utc_now(), now_epoch if now_epoch is not None else time.time()
    session_id = payload.get("session_id")
    known_session = isinstance(session_id, str) and bool(session_id)
    session_key = digest(session_id) if known_session else "unknown-session"
    with state_lock(state_dir):
        store = read_json(state_dir / "sessions.json", {})
        if not isinstance(store, dict):
            store = {}
        # 只保留最近一天的事件摘要，最多64个会话；不存会话原文/路径。
        sessions = {key: value for key, value in store.items()
                    if isinstance(value, dict) and isinstance(value.get("updatedEpoch"), (float, int))
                    and now_epoch - value["updatedEpoch"] < 86400}
        current = update_session(sessions.get(session_key, new_session(now, now_epoch)), event, payload, now, now_epoch)
        sessions[session_key] = current
        sessions = dict(sorted(sessions.items(), key=lambda item: item[1]["updatedEpoch"], reverse=True)[:64])
        active = [(key, value) for key, value in sessions.items()
                  if value.get("active") and now_epoch - value["updatedEpoch"] <= STALE_SECONDS]
        priority = {"waiting_user": 3, "working": 2, "thinking": 1}
        if active:
            selected_key, selected = max(active, key=lambda item: (priority.get(item[1]["state"], 0), item[1]["updatedEpoch"]))
        else:
            selected_key, selected = session_key, current
        message = selected["message"]
        if len(active) > 1:
            message = "有多个 WorkBuddy 任务正在进行"
        status = {"schemaVersion": 1, "state": selected["state"], "message": message,
                  "updatedAt": selected["updatedAt"], "event": selected["event"], "source": source,
                  "sessionHash": selected_key, "activeSessionCount": len(active),
                  "activeToolCount": len(selected.get("tools", [])) + selected.get("anonymousTools", 0),
                  "lastObservedAt": now}
        metadata = {"timestamp": now, "source": source, "event": event, "sessionHash": session_key,
                    "sessionKnown": known_session, "toolName": safe_identifier(payload.get("tool_name")),
                    "notificationType": safe_identifier(payload.get("notification_type")),
                    "sessionState": current["state"], "displayState": status["state"],
                    "activeSessionCount": len(active)}
        write_atomic(state_dir / "sessions.json", sessions)
        write_atomic(state_dir / "status.json", status)
        log = state_dir / "events.jsonl"
        if log.exists() and log.stat().st_size > 1024 * 1024:
            os.replace(log, state_dir / "events.previous.jsonl")
        with log.open("a", encoding="utf-8", newline="\n") as handle:
            handle.write(json.dumps(metadata, ensure_ascii=False, separators=(",", ":")) + "\n")
        return status


def read_payload() -> dict:
    # 超长输入仍读完管道，但不保留正文，避免提前断管影响宿主。
    stream = getattr(sys.stdin, "buffer", None)
    if stream is None:
        return {}
    chunks, total = [], 0
    while True:
        chunk = stream.read(65536)
        if not chunk:
            break
        total += len(chunk)
        if total <= MAX_PAYLOAD_BYTES:
            chunks.append(chunk)
        else:
            chunks = []
    if total > MAX_PAYLOAD_BYTES:
        raise ValueError("payload too large")
    if total == 0:
        return {}
    value = json.loads(b"".join(chunks).decode("utf-8-sig"))
    if not isinstance(value, dict):
        raise ValueError("expected object")
    return value


def validate_live_payload(event: str, payload: dict, expected_cwd: Path | None) -> None:
    if payload.get("hook_event_name") != event:
        raise ValueError("event_mismatch")
    if not isinstance(payload.get("session_id"), str) or not payload["session_id"].strip():
        raise ValueError("missing_session")
    if expected_cwd is not None:
        cwd = payload.get("cwd")
        if not isinstance(cwd, str) or not cwd:
            raise ValueError("missing_cwd")
        normalize = lambda value: os.path.normcase(str(Path(value).resolve())).rstrip("\\/")
        if normalize(cwd) != normalize(expected_cwd):
            raise ValueError("outside_test_workspace")


def record_diagnostic(state_dir: Path, event: str, code: str) -> None:
    try:
        with state_lock(state_dir):
            with (state_dir / "bridge-diagnostics.jsonl").open("a", encoding="utf-8", newline="\n") as handle:
                handle.write(json.dumps({"timestamp":utc_now(),"event":event if event in EVENTS else "unknown",
                                         "code":code},separators=(",", ":")) + "\n")
    except Exception:
        pass


class QuietParser(argparse.ArgumentParser):
    def error(self, message):
        raise ValueError("invalid bridge arguments")


def main() -> int:
    # Hook 辅助显示不得代替宿主审批。所有失败均静默退出0，绝不返回allow/deny JSON。
    state_dir, event = DEFAULT_STATE_DIR, "unknown"
    try:
        parser = QuietParser(add_help=False)
        parser.add_argument("event")
        parser.add_argument("--state-dir", type=Path, default=DEFAULT_STATE_DIR)
        parser.add_argument("--source", default="workbuddy-hook")
        parser.add_argument("--expected-cwd", type=Path)
        args = parser.parse_args()
        state_dir, event = args.state_dir.resolve(), args.event
        payload = read_payload()
        if args.source == "workbuddy-hook":
            validate_live_payload(event, payload, args.expected_cwd)
        apply_event(state_dir, event, payload, source=args.source)
    except Exception as exc:
        known_codes = {"event_mismatch","missing_session","missing_cwd","outside_test_workspace"}
        code = str(exc) if isinstance(exc, ValueError) and str(exc) in known_codes else type(exc).__name__
        record_diagnostic(state_dir, event, code)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
