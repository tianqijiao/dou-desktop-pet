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
import shlex
import sqlite3
import sys
import time
from urllib.parse import quote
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
DEFAULT_WORKBUDDY_DB = Path.home() / ".workbuddy" / "workbuddy.db"
MAX_TASK_TITLE = 14
HOOK_EVENTS = (
    "SessionStart", "UserPromptSubmit", "PreToolUse", "PostToolUse", "PostToolUseFailure",
    "PermissionRequest", "PermissionDenied", "Notification", "Stop", "FinalStop", "SessionEnd",
)
TOOL_EVENTS = {"PreToolUse", "PostToolUse", "PostToolUseFailure"}
MESSAGES = {
    "startup": "来啦来啦，今天一起搞定什么？",
    "thinking": "收到！让我想想怎么拆解最顺手…",
    "working": "动手干活啦，进度我帮你盯着~",
    "busy": "火力全开！好几个活一起冲刺中~",
    "waiting_user": "呼唤本尊！WorkBuddy 等你点确认~",
    "responded": "搞定啦！快去看看新鲜结果吧~",
    "error": "哎呀刚才卡壳了，去看看啥情况吧~",
    "idle": "我就安静蹲在桌角，随时陪你开工~",
}


def utc_now() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z")


def digest(value: str) -> str:
    return hashlib.sha256(value.encode("utf-8")).hexdigest()[:20]


def safe_identifier(value: object) -> str | None:
    if isinstance(value, str) and re.fullmatch(r"[A-Za-z0-9_.-]{1,100}", value):
        return value
    return None


def sanitize_task_title(value: object) -> str | None:
    if not isinstance(value, str):
        return None
    title = "".join(" " if ord(char) < 32 or ord(char) == 127 else char for char in value.strip())
    title = re.sub(r"\s+", " ", title).strip()
    if (not title or re.match(r"^[A-Za-z]:[\\/]", title)
            or title.startswith(("\\\\", "/Users/", "/home/", "/tmp/")) or "://" in title):
        return None
    return title if len(title) <= MAX_TASK_TITLE else title[:MAX_TASK_TITLE - 1] + "…"


def lookup_task_title(session_id: str | None, db_path: Path | None) -> str | None:
    connection = None
    try:
        if not isinstance(session_id, str) or not session_id.strip() or db_path is None or not db_path.is_file():
            return None
        resolved = db_path.resolve()
        database_path = resolved.as_posix()
        raw_uri = f"file:{database_path}?mode=ro"
        compact_uri = f"file:{quote(database_path, safe='/:')}?mode=ro"
        standard_uri = f"{resolved.as_uri()}?mode=ro"
        database_uri = standard_uri if any(char in database_path for char in "#%?") else raw_uri
        fallback_uri = compact_uri if database_uri == standard_uri else standard_uri
        try:
            connection = sqlite3.connect(database_uri, uri=True, timeout=0.3)
        except sqlite3.OperationalError:
            connection = sqlite3.connect(fallback_uri, uri=True, timeout=0.3)
        row = connection.execute("SELECT custom_title, title FROM sessions WHERE id = ?", (session_id,)).fetchone()
        if row is not None:
            return sanitize_task_title(row[0]) or sanitize_task_title(row[1])
    except Exception:
        return None
    finally:
        if connection is not None:
            try:
                connection.close()
            except Exception:
                pass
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
def file_lock(path: Path, timeout: float = 0.75):
    import msvcrt

    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("a+b") as handle:
        if handle.tell() == 0:
            handle.write(b"\0")
            handle.flush()
        deadline = time.monotonic() + timeout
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


@contextmanager
def state_lock(directory: Path):
    """并行工具事件共享一个短锁；争用过长时静默放弃，不阻塞 WorkBuddy。"""
    with file_lock(directory / ".bridge.lock"):
        yield


def preferred_python(python_path: Path | None = None) -> Path:
    if python_path is not None:
        return python_path.expanduser().resolve()
    executable = Path(sys.executable).resolve()
    windowless = executable.with_name("pythonw.exe")
    return windowless if windowless.is_file() else executable


def hook_command(event: str, state_dir: Path, python_path: Path | None = None,
                 bridge_path: Path | None = None) -> str:
    paths = [preferred_python(python_path), bridge_path or Path(__file__), state_dir]
    quoted = []
    for path in paths:
        value = path.expanduser().resolve().as_posix()
        if any(char in value for char in ('"', "\r", "\n", "\0")):
            raise ValueError("A hook path contains unsupported command characters.")
        quoted.append('"' + value + '"')
    return f"{quoted[0]} -I -S {quoted[1]} {event} --state-dir {quoted[2]}"


def is_bridge_command(command: object) -> bool:
    if not isinstance(command, str):
        return False
    quote = None
    for char in command:
        if char in {'"', "'"}:
            quote = None if quote == char else char if quote is None else quote
        elif quote is None and char in "&|<>;\r\n":
            return False
    try:
        lexer = shlex.shlex(command, posix=True)
        lexer.whitespace_split, lexer.commenters, lexer.escape = True, "", ""
        arguments = list(lexer)
    except ValueError:
        return False
    if not arguments:
        return False
    basename = lambda value: value.replace("\\", "/").rsplit("/", 1)[-1].casefold()
    if basename(arguments[0]) == "workbuddy_bridge.py":
        return True
    interpreter = basename(arguments[0])
    known_python = re.fullmatch(r"(?:py|pythonw?(?:[0-9]+(?:\.[0-9]+)*)?)(?:\.exe)?", interpreter) is not None
    index = 1
    while index < len(arguments) and arguments[index].startswith("-"):
        option = arguments[index]
        if option == "--":
            index += 1
            break
        if option in {"-c", "-m", "-"} or option.startswith(("-c", "-m")):
            return False
        index += 2 if option in {"-X", "-W", "--check-hash-based-pycs"} else 1
    canonical_flags = {"-I", "-S"} <= set(arguments[1:index])
    return (known_python or canonical_flags) and index < len(arguments) and basename(arguments[index]) == "workbuddy_bridge.py"


_REMOVED = object()


def strip_bridge_hooks(value: object) -> object:
    """只移除本桥的命令；混合组及其他字段按原结构保留。"""
    if isinstance(value, list):
        return [item for original in value if (item := strip_bridge_hooks(original)) is not _REMOVED]
    if not isinstance(value, dict):
        return value
    if value.get("type") == "command" and is_bridge_command(value.get("command")):
        return _REMOVED
    result = dict(value)
    if isinstance(value.get("hooks"), list):
        result["hooks"] = strip_bridge_hooks(value["hooks"])
        if not result["hooks"] and value["hooks"] and set(value) <= {"hooks", "matcher"}:
            return _REMOVED
    return result


def configure_hooks(settings_path: Path, state_dir: Path, install: bool,
                    python_path: Path | None = None) -> dict:
    settings_path = settings_path.expanduser().resolve()
    summary = {"hooksInstalled": install, "hooksSettingsPath": str(settings_path), "changed": False}
    if not install and not settings_path.exists():
        return summary
    with file_lock(settings_path.with_name("." + settings_path.name + ".dou-hooks.lock"), timeout=3):
        original_data = settings_path.read_bytes() if settings_path.exists() else None
        original = json.loads(original_data.decode("utf-8-sig")) if original_data is not None else {}
        if not isinstance(original, dict) or not isinstance(original.get("hooks", {}), dict):
            raise ValueError("WorkBuddy settings and hooks must be JSON objects; no settings were replaced.")
        settings, hooks = dict(original), {}
        for event, groups in original.get("hooks", {}).items():
            cleaned = strip_bridge_hooks(groups)
            if cleaned is not _REMOVED and (cleaned or cleaned == groups):
                hooks[event] = cleaned
        if install:
            for event in HOOK_EVENTS:
                groups = hooks.get(event, [])
                if not isinstance(groups, list):
                    raise ValueError("Hook event groups must be lists; no settings were replaced.")
                group = {"hooks": [{"type": "command", "command": hook_command(event, state_dir, python_path), "timeout": 5}]}
                if event in TOOL_EVENTS:
                    group["matcher"] = ".*"
                hooks[event] = [*groups, group]
        if hooks:
            settings["hooks"] = hooks
        elif original.get("hooks"):
            settings.pop("hooks", None)
        summary["changed"] = settings != original
        if summary["changed"]:
            current_data = settings_path.read_bytes() if settings_path.exists() else None
            if current_data != original_data:
                raise ValueError("WorkBuddy settings changed during setup; retry with the updated file.")
            write_atomic(settings_path, settings)
    return summary


def new_session(now: str, now_epoch: float) -> dict:
    return {"state": "idle", "message": MESSAGES["idle"], "updatedAt": now,
            "updatedEpoch": now_epoch, "active": False, "tools": [], "anonymousTools": 0,
            "toolNames": {}, "lastToolName": None, "taskTitle": None}


def update_session(previous: dict, event: str, payload: dict, now: str, now_epoch: float,
                   task_title: str | None = None) -> dict:
    session = dict(previous)
    session.update(updatedAt=now, updatedEpoch=now_epoch, event=event)
    session.setdefault("taskTitle", None)
    if task_title:
        session["taskTitle"] = task_title
    tools = list(session.get("tools", []))
    anonymous = max(0, int(session.get("anonymousTools", 0)))
    previous_names = session.get("toolNames", {})
    tool_names = {}
    if isinstance(previous_names, dict):
        for key, value in previous_names.items():
            name = safe_identifier(value)
            if key in tools and name is not None:
                tool_names[key] = name
    last_tool_name = safe_identifier(session.get("lastToolName"))
    tool_id = payload.get("tool_use_id") or payload.get("call_id")
    tool_key = digest(str(tool_id)) if isinstance(tool_id, (str, int)) else None

    if event == "SessionStart":
        session.update(state="idle", message=MESSAGES["startup"], active=False)
        tools, anonymous = [], 0
    elif event == "UserPromptSubmit":
        session.update(state="thinking", message=MESSAGES["thinking"], active=True)
        tools, anonymous = [], 0
    elif event == "PreToolUse":
        tool_name = safe_identifier(payload.get("tool_name"))
        if tool_key:
            if tool_key not in tools:
                tools.append(tool_key)
            if tool_name:
                tool_names[tool_key] = tool_name
        else:
            anonymous += 1
        if tool_name:
            last_tool_name = tool_name
        session.update(state="working", message=MESSAGES["working"], active=True)
    elif event in {"PostToolUse", "PostToolUseFailure"}:
        if tool_key:
            tools = [item for item in tools if item != tool_key]
            tool_names.pop(tool_key, None)
        else:
            anonymous = max(0, anonymous - 1)
        still_working = bool(tools or anonymous)
        if tools:
            last_tool_name = next((tool_names[key] for key in reversed(tools) if key in tool_names),
                                  last_tool_name if anonymous else None)
        elif not anonymous:
            last_tool_name = None
        if event == "PostToolUseFailure":
            message = MESSAGES["error"]
        else:
            message = MESSAGES["working" if still_working else "thinking"]
        session.update(state="working" if still_working else "thinking", message=message, active=True)
    elif event == "PermissionRequest":
        session.update(state="waiting_user", message=MESSAGES["waiting_user"], active=True)
    elif event == "PermissionDenied":
        session.update(state="thinking", message="这次授权没通过，我们再想想别的办法~", active=True)
    elif event == "Notification":
        if payload.get("notification_type") in {"permission_prompt", "elicitation_dialog", "agent_needs_input"}:
            session.update(state="waiting_user", message=MESSAGES["waiting_user"], active=True)
        elif payload.get("notification_type") == "idle_prompt":
            session.update(state="idle", message=MESSAGES["idle"], active=False)
            tools, anonymous = [], 0
    elif event in {"Stop", "FinalStop"}:
        # Stop 只代表本轮回复结束，不是成功验收。
        session.update(state="responded", message=MESSAGES["responded"], active=False)
        tools, anonymous = [], 0
    elif event == "StopFailure":
        session.update(state="error", message=MESSAGES["error"], active=False)
        tools, anonymous = [], 0
    elif event == "SessionEnd":
        session.update(state="idle", message=MESSAGES["idle"], active=False, taskTitle=None)
        tools, anonymous = [], 0
    if (event in {"SessionStart", "UserPromptSubmit", "Stop", "FinalStop", "StopFailure", "SessionEnd"}
            or event == "Notification" and payload.get("notification_type") == "idle_prompt"):
        tool_names, last_tool_name = {}, None
    session.update(tools=tools, anonymousTools=anonymous, toolNames=tool_names, lastToolName=last_tool_name)
    return session


def apply_event(state_dir: Path, event: str, payload: dict, source: str = "workbuddy-hook",
                now: str | None = None, now_epoch: float | None = None,
                workbuddy_db: Path | None = DEFAULT_WORKBUDDY_DB) -> dict:
    if event not in EVENTS or source not in {"workbuddy-hook", "self-test"}:
        raise ValueError("unsupported event or source")
    if event == "Notification" and payload.get("notification_type") == "auth_success":
        status = read_json(state_dir / "status.json", {})
        return status if isinstance(status, dict) else {}
    now, now_epoch = now or utc_now(), now_epoch if now_epoch is not None else time.time()
    session_id = payload.get("session_id")
    known_session = isinstance(session_id, str) and bool(session_id.strip())
    session_key = digest(session_id) if known_session else "unknown-session"
    title_events = {"SessionStart", "UserPromptSubmit", "PreToolUse", "PermissionRequest", "Stop", "FinalStop", "StopFailure"}
    task_title = lookup_task_title(session_id, workbuddy_db) if known_session and event in title_events else None
    with state_lock(state_dir):
        store = read_json(state_dir / "sessions.json", {})
        if not isinstance(store, dict):
            store = {}
        # 只保留最近一天的事件摘要，最多64个会话；不存会话原文/路径。
        sessions = {key: value for key, value in store.items()
                    if isinstance(value, dict) and isinstance(value.get("updatedEpoch"), (float, int))
                    and now_epoch - value["updatedEpoch"] < 86400}
        if event == "Notification" and not known_session:
            candidates = [key for key, value in sessions.items()
                          if value.get("active") and now_epoch - value["updatedEpoch"] <= STALE_SECONDS]
            if len(candidates) == 1:
                session_key = candidates[0]
        current = update_session(sessions.get(session_key, new_session(now, now_epoch)), event, payload, now, now_epoch,
                                 task_title=task_title)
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
            message = MESSAGES["busy"]
        status = {"schemaVersion": 1, "state": selected["state"], "message": message,
                  "updatedAt": selected["updatedAt"], "event": selected["event"], "source": source,
                  "sessionHash": selected_key, "activeSessionCount": len(active),
                  "activeToolCount": len(selected.get("tools", [])) + selected.get("anonymousTools", 0),
                  "toolName": selected.get("lastToolName") if selected["state"] == "working" else None,
                  "taskTitle": selected.get("taskTitle"),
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
    if event == "Notification" and payload.get("notification_type") == "auth_success":
        return
    if event == "Notification" and payload.get("session_id") is not None and not isinstance(payload["session_id"], str):
        raise ValueError("invalid_session")
    if event != "Notification" and (not isinstance(payload.get("session_id"), str) or not payload["session_id"].strip()):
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


def main(argv: list[str] | None = None) -> int:
    # 事件失败静默退出0；设置管理单独报告结果，绝不返回allow/deny JSON。
    for stream in (sys.stdout, sys.stderr):
        if hasattr(stream, "reconfigure"):
            stream.reconfigure(encoding="utf-8")
    state_dir, event = DEFAULT_STATE_DIR, "unknown"
    arguments = sys.argv[1:] if argv is None else argv
    managing = "--install-hooks" in arguments or "--uninstall-hooks" in arguments
    try:
        parser = QuietParser(add_help=False)
        parser.add_argument("event", nargs="?")
        management = parser.add_mutually_exclusive_group()
        management.add_argument("--install-hooks", action="store_true")
        management.add_argument("--uninstall-hooks", action="store_true")
        parser.add_argument("--settings", type=Path, default=Path.home() / ".workbuddy" / "settings.json")
        parser.add_argument("--python", type=Path, dest="python_path")
        parser.add_argument("--state-dir", type=Path, default=DEFAULT_STATE_DIR)
        parser.add_argument("--workbuddy-db", type=Path, default=DEFAULT_WORKBUDDY_DB)
        parser.add_argument("--source", default="workbuddy-hook")
        parser.add_argument("--expected-cwd", type=Path)
        args = parser.parse_args(arguments)
        if managing:
            if args.event is not None:
                raise ValueError("Hook setup cannot be combined with an event.")
            result = configure_hooks(args.settings, args.state_dir, args.install_hooks, args.python_path)
            if sys.stdout is not None:
                print(json.dumps(result, ensure_ascii=False))
            return 0
        if args.event is None:
            raise ValueError("missing event")
        state_dir, event = args.state_dir.resolve(), args.event
        payload = read_payload()
        if event == "Notification" and payload.get("notification_type") == "auth_success":
            return 0
        if args.source == "workbuddy-hook":
            validate_live_payload(event, payload, args.expected_cwd)
        apply_event(state_dir, event, payload, source=args.source, workbuddy_db=args.workbuddy_db)
    except Exception as exc:
        if managing:
            if sys.stderr is not None:
                print(json.dumps({"error": str(exc)}, ensure_ascii=False), file=sys.stderr)
            return 1
        known_codes = {"event_mismatch","missing_session","invalid_session","missing_cwd","outside_test_workspace"}
        code = str(exc) if isinstance(exc, ValueError) and str(exc) in known_codes else type(exc).__name__
        record_diagnostic(state_dir, event, code)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
