"""用可验证的状态/隔离与无审批副作用检查本机事件桥。"""
from pathlib import Path
import concurrent.futures
import importlib.util
import json
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
SCRIPT = ROOT / "tools/workbuddy_bridge.py"
spec = importlib.util.spec_from_file_location("dou_bridge", SCRIPT)
bridge = importlib.util.module_from_spec(spec)
spec.loader.exec_module(bridge)


class BridgeTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(prefix="dou-bridge-test-")
        self.state = Path(self.tmp.name)

    def tearDown(self):
        self.tmp.cleanup()

    def event(self, name, session="A", **extra):
        return bridge.apply_event(self.state, name, {"session_id": session, **extra}, source="self-test")

    def run_cli(self, event, payload, destination=None):
        return subprocess.run([sys.executable, "-I", "-S", str(SCRIPT), event,
                               "--state-dir", str(destination or self.state), "--source", "self-test"],
                              input=payload, text=True, encoding="utf-8", capture_output=True, timeout=5)

    def test_stop_means_reply_ended_not_success(self):
        self.event("UserPromptSubmit")
        self.event("PreToolUse", tool_use_id="t1", tool_name="Write")
        state = self.event("PostToolUse", tool_use_id="t1")
        self.assertEqual(state["state"], "thinking")
        state = self.event("Stop")
        self.assertEqual(state["state"], "responded")
        self.assertNotIn("成功", state["message"])

    def test_other_active_session_survives_one_stop(self):
        self.event("UserPromptSubmit", "A")
        self.event("PreToolUse", "B", tool_use_id="b1")
        state = self.event("Stop", "A")
        self.assertEqual(state["state"], "working")
        self.assertEqual(state["sessionHash"], bridge.digest("B"))
        self.assertEqual(state["activeSessionCount"], 1)

    def test_parallel_tools_keep_working_until_last_returns(self):
        self.event("PreToolUse", tool_use_id="t1")
        self.event("PreToolUse", tool_use_id="t2")
        self.assertEqual(self.event("PostToolUse", tool_use_id="t1")["state"], "working")
        self.assertEqual(self.event("PostToolUse", tool_use_id="t2")["state"], "thinking")

    def test_active_tool_count_tracks_named_and_anonymous_tools(self):
        for event, fields, count in [
            ("PreToolUse", {"tool_use_id": "t1"}, 1),
            ("PreToolUse", {"call_id": "t1"}, 1),
            ("PreToolUse", {}, 2),
            ("PreToolUse", {"call_id": "t2"}, 3),
            ("PostToolUse", {"tool_use_id": "t1"}, 2),
            ("PostToolUseFailure", {}, 1),
            ("PostToolUse", {"call_id": "t2"}, 0),
        ]:
            with self.subTest(event=event, count=count):
                self.event(event, **fields)
                status = json.loads((self.state / "status.json").read_bytes())
                self.assertIs(type(status["activeToolCount"]), int)
                self.assertEqual(status["activeToolCount"], count)

    def test_active_tool_count_belongs_to_selected_session(self):
        self.event("PreToolUse", "A")
        self.event("PreToolUse", "A")
        status = self.event("UserPromptSubmit", "B")
        self.assertEqual((status["activeSessionCount"], status["activeToolCount"]), (2, 2))
        status = self.event("PermissionRequest", "B")
        self.assertEqual((status["state"], status["activeToolCount"]), ("waiting_user", 0))
        self.assertEqual(self.event("Stop", "B")["activeToolCount"], 2)

    def test_no_prompt_paths_or_tool_arguments_are_saved(self):
        marker = "PRIVATE_SENTINEL_53c269b"
        self.event("PreToolUse", session=marker, tool_name="Write", tool_use_id=marker,
                   prompt=marker, tool_input={"path":marker,"content":marker},
                   transcript_path=marker, cwd=marker, last_assistant_message=marker)
        for path in self.state.glob("*.json*"):
            self.assertNotIn(marker, path.read_text(encoding="utf-8"))
        self.assertIsNone(bridge.safe_identifier("C:/Users/private/file.txt"))
        self.assertIsNone(bridge.safe_identifier("C:\\Users\\private\\file.txt"))

    def test_notification_does_not_assume_approval_or_completion(self):
        self.event("UserPromptSubmit")
        state = self.event("Notification", notification_type="auth_success")
        self.assertEqual(state["state"], "thinking")
        self.assertEqual(self.event("PermissionRequest")["state"], "waiting_user")
        self.assertEqual(self.event("PermissionDenied")["state"], "thinking")
        self.assertEqual(self.event("StopFailure")["state"], "error")
        state = self.event("Notification", notification_type="idle_prompt")
        self.assertEqual(state["state"], "idle")
        self.assertEqual(state["activeSessionCount"], 0)

    def test_expired_other_session_does_not_mask_current_stop(self):
        bridge.apply_event(self.state,"PreToolUse",{"session_id":"old"},source="self-test",now_epoch=1)
        self.assertEqual(self.event("Stop", "new")["state"], "responded")

    def test_invalid_input_and_unwritable_target_do_not_output_decisions(self):
        invalid_target = self.state / "file-not-directory"
        invalid_target.write_text("fixture", encoding="utf-8")
        for event, payload, target in [("Stop", "not json", None), ("Unsupported", "{}", None),
                                        ("Stop", "{}", invalid_target), ("Stop", "[]", None)]:
            result = self.run_cli(event, payload, target)
            self.assertEqual((result.returncode,result.stdout,result.stderr),(0,"",""))

    def test_concurrent_processes_keep_atomic_json_and_all_event_records(self):
        def run(index):
            return self.run_cli("PreToolUse", json.dumps({"session_id":"A","tool_use_id":str(index)}))
        with concurrent.futures.ThreadPoolExecutor(max_workers=5) as pool:
            results = list(pool.map(run, range(8)))
        self.assertTrue(all((r.returncode,r.stdout,r.stderr)==(0,"","") for r in results))
        state = json.loads((self.state/"status.json").read_text(encoding="utf-8"))
        sessions = json.loads((self.state/"sessions.json").read_text(encoding="utf-8"))
        self.assertEqual(state["state"], "working")
        self.assertEqual(len(sessions[bridge.digest("A")]["tools"]), 8)
        self.assertEqual(state["activeToolCount"], 8)
        self.assertEqual(len((self.state/"events.jsonl").read_text(encoding="utf-8").splitlines()),8)

    def test_live_cli_requires_real_event_session_and_expected_workspace(self):
        expected = self.state / "expected"
        expected.mkdir()
        command = [sys.executable,"-I","-S",str(SCRIPT),"Stop","--state-dir",str(self.state),
                   "--expected-cwd",str(expected)]
        for payload in [{},{"hook_event_name":"Stop","session_id":"A","cwd":str(self.state)},
                        {"hook_event_name":"PreToolUse","session_id":"A","cwd":str(expected)}]:
            result = subprocess.run(command,input=json.dumps(payload),text=True,encoding="utf-8",capture_output=True,timeout=5)
            self.assertEqual((result.returncode,result.stdout,result.stderr),(0,"",""))
            self.assertFalse((self.state/"status.json").exists())
        payload={"hook_event_name":"Stop","session_id":"A","cwd":str(expected)}
        result=subprocess.run(command,input=json.dumps(payload),text=True,encoding="utf-8",capture_output=True,timeout=5)
        self.assertEqual((result.returncode,result.stdout,result.stderr),(0,"",""))
        self.assertEqual(json.loads((self.state/"status.json").read_text(encoding="utf-8"))["source"],"workbuddy-hook")


if __name__ == "__main__":
    unittest.main(verbosity=2)
