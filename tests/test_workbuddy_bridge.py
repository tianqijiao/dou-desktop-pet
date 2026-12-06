"""用可验证的状态/隔离与无审批副作用检查本机事件桥。"""
from contextlib import closing
from pathlib import Path
import concurrent.futures
import importlib.util
import json
import sqlite3
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
SCRIPT = ROOT / "tools/workbuddy_bridge.py"
spec = importlib.util.spec_from_file_location("dou_bridge", SCRIPT)
bridge = importlib.util.module_from_spec(spec)
spec.loader.exec_module(bridge)


class BridgeTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(prefix="dou-bridge-test-")
        self.state = Path(self.tmp.name)
        self.workbuddy_db = self.state / "missing-workbuddy.db"

    def tearDown(self):
        self.tmp.cleanup()

    def event(self, name, session="A", **extra):
        return bridge.apply_event(self.state, name, {"session_id": session, **extra}, source="self-test",
                                  workbuddy_db=self.workbuddy_db)

    def run_cli(self, event, payload, destination=None, workbuddy_db=None):
        return subprocess.run([sys.executable, "-I", "-S", str(SCRIPT), event,
                               "--state-dir", str(destination or self.state), "--source", "self-test",
                               "--workbuddy-db", str(workbuddy_db or self.workbuddy_db)],
                              input=payload, text=True, encoding="utf-8", capture_output=True, timeout=5)

    def create_task_database(self, rows, db_path=None):
        self.workbuddy_db = db_path or self.state / "task-fixture.db"
        with closing(sqlite3.connect(self.workbuddy_db)) as connection:
            connection.execute("CREATE TABLE sessions (id TEXT PRIMARY KEY, custom_title TEXT, title TEXT)")
            connection.executemany("INSERT INTO sessions (id, custom_title, title) VALUES (?, ?, ?)", rows)
            connection.commit()
        return self.workbuddy_db

    def stored_session(self, session="A"):
        return json.loads((self.state / "sessions.json").read_bytes())[bridge.digest(session)]

    def test_task_title_sanitization_rules(self):
        for value in (None, False, 7, 3.5, [], {}, "", " \t\n\u3000", "\x00\x1f\x7f"):
            with self.subTest(value=value):
                self.assertIsNone(bridge.sanitize_task_title(value))
        for value in (r"C:\private\file.txt", "q:/private/file.txt", r"\\server\share\file.txt",
                      "/Users/private/file.txt", "/home/private/file.txt", "/tmp/private/file.txt",
                      "https://example.test", "任务 ftp://example.test", "  C:/private/file.txt\n"):
            with self.subTest(value=value):
                self.assertIsNone(bridge.sanitize_task_title(value))
        self.assertEqual(bridge.sanitize_task_title("  检查\x00\x1f标题\x7f\t 内容\n\u3000  "), "检查 标题 内容")
        self.assertEqual(bridge.sanitize_task_title("第一步：检查文件"), "第一步：检查文件")
        self.assertEqual(bridge.sanitize_task_title("甲" * 14), "甲" * 14)
        self.assertEqual(bridge.sanitize_task_title("甲" * 15), "甲" * 13 + "…")
        self.assertEqual(bridge.sanitize_task_title("a" * 13 + "秘密尾部"), "a" * 13 + "…")

    def test_title_lookup_prefers_clean_custom_title_and_falls_back_to_title(self):
        database = self.create_task_database([
            ("custom", "  自定义\t标题  ", "普通标题"),
            ("blank", " \n\x00 ", "  默认\x7f标题  "),
            ("path", "C:/private/file.txt", "安全标题"),
            ("url", "https://example.test", "另一标题"),
            ("empty", None, " /home/private/file.txt "),
            ("long", "甲" * 20, "未选标题"),
            ("quoted' OR 1 = 1 --", None, "精确匹配标题"),
        ])
        before = database.read_bytes()
        for session, expected in (("custom", "自定义 标题"), ("blank", "默认 标题"), ("path", "安全标题"),
                                  ("url", "另一标题"), ("empty", None), ("long", "甲" * 13 + "…"),
                                  ("quoted' OR 1 = 1 --", "精确匹配标题"), ("absent", None)):
            with self.subTest(session=session):
                self.assertEqual(bridge.lookup_task_title(session, database), expected)
        self.assertEqual(before, database.read_bytes())

    def test_title_lookup_uses_read_only_connection_and_closes_it(self):
        database = self.create_task_database([("A", None, "任务标题")])
        connection = sqlite3.connect(database)
        with patch.object(bridge.sqlite3, "connect", return_value=connection) as connect:
            self.assertEqual(bridge.lookup_task_title("A", database), "任务标题")
        connect.assert_called_once_with(f"file:{database.resolve().as_posix()}?mode=ro", uri=True, timeout=0.3)
        with self.assertRaises(sqlite3.ProgrammingError):
            connection.execute("SELECT 1")
        connection = sqlite3.connect(database)
        connection.execute("DROP TABLE sessions")
        connection.commit()
        with patch.object(bridge.sqlite3, "connect", return_value=connection):
            self.assertIsNone(bridge.lookup_task_title("A", database))
        with self.assertRaises(sqlite3.ProgrammingError):
            connection.execute("SELECT 1")

    def test_title_lookup_handles_reserved_uri_characters_in_database_paths(self):
        directory = self.state / "task # 100% folder"
        directory.mkdir()
        database = self.create_task_database([("A", "特殊路径标题", None)], directory / "task # 50%.db")
        before = database.read_bytes()
        self.assertEqual(bridge.lookup_task_title("A", database), "特殊路径标题")
        self.assertEqual(before, database.read_bytes())
        result = self.run_cli("UserPromptSubmit", '{"session_id":"A"}')
        self.assertEqual((result.returncode, result.stdout, result.stderr), (0, "", ""))
        self.assertEqual(json.loads((self.state / "status.json").read_bytes())["taskTitle"], "特殊路径标题")
        self.assertEqual([database.name], sorted(path.name for path in directory.iterdir()))

    def test_title_lookup_can_fall_back_to_another_read_only_uri(self):
        database = self.create_task_database([("A", None, "回退路径标题")])
        connection = sqlite3.connect(database)
        with patch.object(bridge.sqlite3, "connect", side_effect=[sqlite3.OperationalError("uri"), connection]) as connect:
            self.assertEqual(bridge.lookup_task_title("A", database), "回退路径标题")
        self.assertEqual(connect.call_count, 2)
        self.assertEqual(connect.call_args_list[0].args, (f"file:{database.resolve().as_posix()}?mode=ro",))
        self.assertEqual(connect.call_args_list[1].args, (f"{database.resolve().as_uri()}?mode=ro",))
        for call in connect.call_args_list:
            self.assertEqual(call.kwargs, {"uri": True, "timeout": 0.3})
        with self.assertRaises(sqlite3.ProgrammingError):
            connection.execute("SELECT 1")

    def test_title_lookup_ignores_missing_locked_corrupt_and_changed_databases(self):
        with patch.object(bridge.sqlite3, "connect") as connect:
            for session, database in ((None, self.workbuddy_db), ("", self.workbuddy_db),
                                      ("  ", self.workbuddy_db), ("A", None), ("A", self.workbuddy_db)):
                self.assertIsNone(bridge.lookup_task_title(session, database))
            connect.assert_not_called()
        corrupt = self.state / "corrupt.db"
        corrupt.write_bytes(b"not a database")
        self.assertIsNone(bridge.lookup_task_title("A", corrupt))
        database = self.create_task_database([("A", None, "任务标题")])
        with closing(sqlite3.connect(database)) as connection:
            connection.execute("BEGIN EXCLUSIVE")
            self.assertIsNone(bridge.lookup_task_title("A", database))
        with closing(sqlite3.connect(database)) as connection:
            connection.execute("ALTER TABLE sessions RENAME COLUMN custom_title TO renamed_title")
            connection.commit()
        self.assertIsNone(bridge.lookup_task_title("A", database))

    def test_task_title_is_refreshed_from_database_on_each_supported_event(self):
        database = self.create_task_database([("A", None, "初始标题")])
        for index, event in enumerate(("SessionStart", "UserPromptSubmit", "PreToolUse", "PermissionRequest",
                                       "Stop", "FinalStop", "StopFailure")):
            title = f"更新标题{index}"
            with closing(sqlite3.connect(database)) as connection:
                connection.execute("UPDATE sessions SET title = ? WHERE id = ?", (title, "A"))
                connection.commit()
            status = self.event(event, tool_use_id="t1", tool_name="Read")
            self.assertEqual(status["taskTitle"], title)
            self.assertEqual(self.stored_session()["taskTitle"], title)
            if event == "PreToolUse":
                self.assertEqual(status["toolName"], "Read")

    def test_title_queries_only_use_known_sessions_and_supported_events(self):
        title_events = {"SessionStart", "UserPromptSubmit", "PreToolUse", "PermissionRequest",
                        "Stop", "FinalStop", "StopFailure"}
        for event in sorted(bridge.EVENTS):
            with self.subTest(event=event), patch.object(bridge, "lookup_task_title", return_value=None) as lookup:
                self.event(event)
                self.assertEqual(lookup.call_count, int(event in title_events))
                if event in title_events:
                    lookup.assert_called_once_with("A", self.workbuddy_db)
            for session in (None, "", "  "):
                with patch.object(bridge, "lookup_task_title") as lookup:
                    self.event(event, session=session)
                    lookup.assert_not_called()

    def test_titles_survive_notifications_and_ends_of_replies_but_not_session_boundaries(self):
        self.create_task_database([("A", "任务标题", "默认标题")])
        self.event("UserPromptSubmit")
        self.workbuddy_db = self.state / "missing-again.db"
        for event, fields in (("PreToolUse", {"tool_name": "Read", "tool_use_id": "t1"}),
                              ("PermissionRequest", {}), ("Notification", {"notification_type": "permission_prompt"}),
                              ("Stop", {}), ("FinalStop", {}), ("StopFailure", {}),
                              ("Notification", {"notification_type": "idle_prompt"})):
            self.assertEqual(self.event(event, **fields)["taskTitle"], "任务标题")
        self.assertIsNone(self.event("SessionEnd")["taskTitle"])
        with patch.object(bridge, "lookup_task_title", return_value="新任务标题"):
            self.assertEqual(self.event("SessionStart")["taskTitle"], "新任务标题")
        self.assertEqual(self.event("SessionStart")["taskTitle"], "新任务标题")
        self.assertIsNone(self.event("SessionStart", "new-session")["taskTitle"])
        self.assertEqual(self.stored_session()["taskTitle"], "新任务标题")
        self.assertIsNone(self.event("SessionEnd")["taskTitle"])
        self.assertIsNone(self.event("SessionStart")["taskTitle"])

    def test_task_titles_and_tool_names_belong_to_the_selected_session(self):
        self.create_task_database([("A", "任务甲", None), ("B", None, "任务乙")])
        self.event("PreToolUse", "A", tool_name="Read", tool_use_id="a1")
        status = self.event("UserPromptSubmit", "B")
        self.assertEqual((status["taskTitle"], status["toolName"]), ("任务甲", "Read"))
        status = self.event("PermissionRequest", "B")
        self.assertEqual((status["taskTitle"], status["toolName"]), ("任务乙", None))
        status = self.event("FinalStop", "B")
        self.assertEqual((status["taskTitle"], status["toolName"]), ("任务甲", "Read"))

    def test_parallel_tool_names_follow_remaining_tools_and_clear_after_the_last_one(self):
        for identifier, name in (("t1", "Read"), ("t2", "Write"), ("t3", "Shell")):
            status = self.event("PreToolUse", tool_use_id=identifier, tool_name=name)
            self.assertEqual(status["toolName"], name)
        self.assertEqual(self.event("PostToolUse", tool_use_id="t2")["toolName"], "Shell")
        self.assertEqual(self.event("PostToolUseFailure", tool_use_id="t3")["toolName"], "Read")
        status = self.event("PostToolUse", tool_use_id="t1")
        self.assertEqual((status["state"], status["activeToolCount"], status["toolName"]), ("thinking", 0, None))
        self.assertEqual(self.stored_session()["toolNames"], {})
        self.assertIsNone(self.stored_session()["lastToolName"])

    def test_anonymous_tools_preserve_last_name_until_they_finish(self):
        self.event("PreToolUse", tool_use_id="t1", tool_name="Read")
        self.assertEqual(self.event("PreToolUse", tool_name="Shell")["toolName"], "Shell")
        status = self.event("PostToolUse", tool_use_id="t1")
        self.assertEqual((status["activeToolCount"], status["toolName"]), (1, "Shell"))
        self.assertIsNone(self.event("PostToolUse")["toolName"])
        self.event("PreToolUse", tool_use_id="t1", tool_name="Read")
        self.event("PreToolUse", tool_use_id="t2")
        self.assertIsNone(self.event("PostToolUse", tool_use_id="t1")["toolName"])

    def test_anonymous_and_unnamed_tools_preserve_the_last_name_while_anonymous_work_remains(self):
        self.event("PreToolUse", tool_use_id="t1", tool_name="Read")
        self.event("PreToolUse", tool_name="Shell")
        self.event("PreToolUse", tool_use_id="t2")
        status = self.event("PostToolUse", tool_use_id="t1")
        self.assertEqual((status["activeToolCount"], status["toolName"]), (2, "Shell"))
        self.assertEqual(self.stored_session()["toolNames"], {})
        status = self.event("PostToolUse", tool_use_id="t2")
        self.assertEqual((status["activeToolCount"], status["toolName"]), (1, "Shell"))
        self.assertIsNone(self.event("PostToolUse")["toolName"])

    def test_tool_names_are_identifiers_and_reset_with_work(self):
        for event, fields in (("SessionStart", {}), ("UserPromptSubmit", {}), ("Stop", {}),
                              ("FinalStop", {}), ("StopFailure", {}), ("SessionEnd", {}),
                              ("Notification", {"notification_type": "idle_prompt"})):
            with self.subTest(event=event):
                self.event("PreToolUse", tool_use_id="t1", tool_name="Read")
                status = self.event(event, **fields)
                session = self.stored_session()
                self.assertEqual((status["activeToolCount"], status["toolName"]), (0, None))
                self.assertEqual(session["toolNames"], {})
                self.assertIsNone(session["lastToolName"])
        status = self.event("PreToolUse", tool_use_id="t1", tool_name="C:/private/file.txt")
        self.assertIsNone(status["toolName"])
        self.assertEqual(self.stored_session()["toolNames"], {})

    def test_legacy_session_summaries_can_gain_titles_and_tool_names(self):
        self.create_task_database([("A", None, "迁移后标题")])
        session = bridge.new_session(bridge.utc_now(), bridge.time.time())
        for key in ("toolNames", "lastToolName", "taskTitle"):
            session.pop(key)
        session.update(state="working", active=True, tools=[bridge.digest("old-tool")])
        (self.state / "sessions.json").write_text(json.dumps({bridge.digest("A"): session}), encoding="utf-8")
        status = self.event("PreToolUse", tool_use_id="new-tool", tool_name="Write")
        self.assertEqual((status["activeToolCount"], status["taskTitle"], status["toolName"]), (2, "迁移后标题", "Write"))
        self.assertIsNone(self.event("PostToolUse", tool_use_id="new-tool")["toolName"])

    def test_event_log_keeps_its_metadata_schema_and_omits_titles_and_sensitive_payload(self):
        title = "仅限状态的任务标题"
        self.create_task_database([("A", None, title)])
        marker = "PRIVATE_SENTINEL_9fa327c"

        class MetadataOnlyPayload(dict):
            def get(self, key, default=None):
                if key in {"prompt", "tool_input", "cwd", "transcript_path", "last_assistant_message"}:
                    raise AssertionError("sensitive payload accessed")
                return super().get(key, default)

        payload = MetadataOnlyPayload(session_id="A", tool_name="Read", tool_use_id="t1", prompt=marker,
                                      tool_input={"content": marker}, cwd=marker, transcript_path=marker,
                                      last_assistant_message=marker)
        status = bridge.apply_event(self.state, "PreToolUse", payload, source="self-test",
                                    workbuddy_db=self.workbuddy_db)
        self.assertEqual(status["taskTitle"], title)
        metadata = json.loads((self.state / "events.jsonl").read_text(encoding="utf-8").splitlines()[-1])
        self.assertEqual(set(metadata), {"timestamp", "source", "event", "sessionHash", "sessionKnown", "toolName",
                                         "notificationType", "sessionState", "displayState", "activeSessionCount"})
        self.assertNotIn(title, (self.state / "events.jsonl").read_text(encoding="utf-8"))
        for path in self.state.glob("*.json*"):
            self.assertNotIn(marker, path.read_text(encoding="utf-8"))

    def test_missing_and_corrupt_databases_leave_the_cli_silent_with_no_title(self):
        corrupt = self.state / "corrupt.db"
        corrupt.write_bytes(b"not a database")
        for database in (self.workbuddy_db, corrupt):
            result = self.run_cli("UserPromptSubmit", '{"session_id":"A"}', workbuddy_db=database)
            self.assertEqual((result.returncode, result.stdout, result.stderr), (0, "", ""))
            status = json.loads((self.state / "status.json").read_bytes())
            self.assertIsNone(status["taskTitle"])
        self.assertFalse((self.state / "bridge-diagnostics.jsonl").exists())

    def test_cli_can_use_a_fixture_database_for_title_lookup(self):
        self.create_task_database([("A", "指定库标题", "备用标题")])
        result = self.run_cli("PreToolUse", '{"session_id":"A","tool_name":"Read","tool_use_id":"t1"}')
        self.assertEqual((result.returncode, result.stdout, result.stderr), (0, "", ""))
        status = json.loads((self.state / "status.json").read_bytes())
        self.assertEqual((status["taskTitle"], status["toolName"]), ("指定库标题", "Read"))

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
        bridge.apply_event(self.state,"PreToolUse",{"session_id":"old"},source="self-test",now_epoch=1,
                           workbuddy_db=self.workbuddy_db)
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
                   "--expected-cwd",str(expected),"--workbuddy-db",str(self.workbuddy_db)]
        for payload in [{},{"hook_event_name":"Stop","session_id":"A","cwd":str(self.state)},
                        {"hook_event_name":"PreToolUse","session_id":"A","cwd":str(expected)}]:
            result = subprocess.run(command,input=json.dumps(payload),text=True,encoding="utf-8",capture_output=True,timeout=5)
            self.assertEqual((result.returncode,result.stdout,result.stderr),(0,"",""))
            self.assertFalse((self.state/"status.json").exists())
        payload={"hook_event_name":"Stop","session_id":"A","cwd":str(expected)}
        result=subprocess.run(command,input=json.dumps(payload),text=True,encoding="utf-8",capture_output=True,timeout=5)
        self.assertEqual((result.returncode,result.stdout,result.stderr),(0,"",""))
        self.assertEqual(json.loads((self.state/"status.json").read_text(encoding="utf-8"))["source"],"workbuddy-hook")

    def live_notification(self, payload):
        return subprocess.run([sys.executable, "-I", "-S", str(SCRIPT), "Notification",
                               "--state-dir", str(self.state), "--workbuddy-db", str(self.workbuddy_db)], input=json.dumps(payload),
                              text=True, encoding="utf-8", capture_output=True, timeout=5)

    def test_auth_notifications_without_a_session_are_silent_and_do_not_create_state(self):
        for payload in ({}, {"session_id": ""}, {"session_id": "  "}, {"session_id": None}):
            for metadata in ({}, {"hook_event_name": "Notification"}):
                result = self.live_notification({"notification_type": "auth_success", **metadata, **payload})
                self.assertEqual((result.returncode, result.stdout, result.stderr), (0, "", ""))
        self.assertEqual([], list(self.state.iterdir()))

    def test_auth_notifications_preserve_every_existing_file_and_active_state(self):
        status = self.event("PreToolUse", tool_use_id="live-tool")
        before = {path.name: path.read_bytes() for path in self.state.iterdir()}
        for payload in ({}, {"session_id": ""}, {"session_id": "A"}):
            for metadata in ({}, {"hook_event_name": "Notification"}):
                result = self.live_notification({"notification_type": "auth_success", **metadata, **payload})
                self.assertEqual((result.returncode, result.stdout, result.stderr), (0, "", ""))
                self.assertEqual(before, {path.name: path.read_bytes() for path in self.state.iterdir()})
        self.assertEqual(status, bridge.apply_event(self.state, "Notification", {"notification_type": "auth_success"},
                                                   workbuddy_db=self.workbuddy_db))

    def test_notifications_without_ids_follow_the_only_active_session(self):
        self.event("UserPromptSubmit")
        for session in (None, "", "  "):
            result = self.live_notification({"hook_event_name": "Notification", "notification_type": "permission_prompt",
                                             "session_id": session})
            self.assertEqual((result.returncode, result.stdout, result.stderr), (0, "", ""))
            status = json.loads((self.state / "status.json").read_bytes())
            self.assertEqual((status["state"], status["sessionHash"], status["activeSessionCount"]),
                             ("waiting_user", bridge.digest("A"), 1))
        self.assertEqual(self.event("Stop")["activeSessionCount"], 0)

    def test_sessionless_idle_notification_does_not_interrupt_other_active_sessions(self):
        self.event("PreToolUse", "A")
        self.event("PreToolUse", "B")
        result = self.live_notification({"hook_event_name": "Notification", "notification_type": "idle_prompt"})
        self.assertEqual((result.returncode, result.stdout, result.stderr), (0, "", ""))
        status = json.loads((self.state / "status.json").read_bytes())
        self.assertEqual((status["state"], status["activeSessionCount"]), ("working", 2))

    def test_notification_without_sessions_can_show_a_global_wait(self):
        result = self.live_notification({"hook_event_name": "Notification", "notification_type": "permission_prompt"})
        self.assertEqual((result.returncode, result.stdout, result.stderr), (0, "", ""))
        status = json.loads((self.state / "status.json").read_bytes())
        self.assertEqual((status["state"], status["sessionHash"]), ("waiting_user", "unknown-session"))
        metadata = json.loads((self.state / "events.jsonl").read_text(encoding="utf-8").splitlines()[-1])
        self.assertFalse(metadata["sessionKnown"])

    def test_windowless_python_needs_no_standard_streams(self):
        payload = {"hook_event_name": "UserPromptSubmit", "session_id": "A"}
        with patch.object(bridge.sys, "stdout", None), patch.object(bridge.sys, "stderr", None):
            with patch.object(bridge, "read_payload", return_value=payload):
                self.assertEqual(bridge.main(["UserPromptSubmit", "--state-dir", str(self.state),
                                              "--workbuddy-db", str(self.workbuddy_db)]), 0)
        self.assertEqual(json.loads((self.state / "status.json").read_bytes())["state"], "thinking")

    def test_warm_messages_and_busy_display(self):
        for event, message in (("SessionStart", "startup"), ("UserPromptSubmit", "thinking"),
                               ("PreToolUse", "working"), ("PermissionRequest", "waiting_user"),
                               ("Stop", "responded"), ("StopFailure", "error"), ("SessionEnd", "idle")):
            self.assertEqual(self.event(event)["message"], bridge.MESSAGES[message])
        self.event("PreToolUse", "A")
        self.assertEqual(self.event("PreToolUse", "B")["message"], bridge.MESSAGES["busy"])

    def test_preferred_interpreter_uses_pythonw_unless_overridden(self):
        interpreter = self.state / "运行环境 with spaces" / "python.exe"
        interpreter.parent.mkdir()
        interpreter.touch()
        with patch.object(bridge.sys, "executable", str(interpreter)):
            self.assertEqual(bridge.preferred_python(), interpreter)
            windowless = interpreter.with_name("pythonw.exe")
            windowless.touch()
            self.assertEqual(bridge.preferred_python(), windowless)
            override = interpreter.with_name("custom-python.exe")
            self.assertEqual(bridge.preferred_python(override), override)

    def hook_cli(self, operation, settings, *extra):
        return subprocess.run([sys.executable, "-I", "-S", str(SCRIPT), operation,
                               "--settings", str(settings), "--state-dir", str(self.state / "状态 with spaces"),
                               "--workbuddy-db", str(self.workbuddy_db), *extra],
                              text=True, encoding="utf-8", capture_output=True, timeout=5)

    def test_hook_install_is_idempotent_and_writes_exact_quoted_commands(self):
        settings = self.state / "config" / "settings.json"
        interpreter = self.state / "自定义 Python" / "pythonw.exe"
        for index in range(2):
            result = self.hook_cli("--install-hooks", settings, "--python", str(interpreter))
            self.assertEqual((result.returncode, result.stderr), (0, ""))
            summary = json.loads(result.stdout)
            self.assertEqual(summary["changed"], index == 0)
            self.assertTrue(summary["hooksInstalled"])
            self.assertEqual(summary["hooksSettingsPath"], str(settings))
            data = json.loads(settings.read_bytes())
            self.assertEqual(set(data["hooks"]), set(bridge.HOOK_EVENTS))
            for event in bridge.HOOK_EVENTS:
                groups = data["hooks"][event]
                self.assertEqual(len(groups), 1)
                expected = (f'"{interpreter.as_posix()}" -I -S "{SCRIPT.as_posix()}" {event}'
                            f' --state-dir "{(self.state / "状态 with spaces").as_posix()}"')
                self.assertEqual(groups[0]["hooks"], [{"type": "command", "command": expected, "timeout": 5}])
                self.assertEqual(groups[0].get("matcher"), ".*" if event in {"PreToolUse", "PostToolUse", "PostToolUseFailure"} else None)
                self.assertNotIn("--expected-cwd", expected)
        self.assertFalse((self.state / "状态 with spaces").exists())

    def test_hook_install_and_remove_preserve_nested_mixed_third_party_groups(self):
        settings = self.state / "settings.json"
        foreign = {"type": "command", "command": '"python.exe" "other.py" Stop', "timeout": 9}
        misleading = {"type": "command", "command": 'echo "workbuddy_bridge.py" Stop --state-dir "elsewhere"'}
        managed = {"type": "command", "command": bridge.hook_command("Stop", self.state)}
        retained = {"theme": "unchanged", "hooks": {
            "Stop": [{"matcher": "custom", "hooks": [{"hooks": [foreign]}, misleading], "note": "keep"}],
            "CustomEvent": [{"hooks": [foreign]}], "EmptyEvent": [],
        }}
        original = json.loads(json.dumps(retained))
        original["hooks"]["Stop"][0]["hooks"][0]["hooks"].insert(0, managed)
        original["hooks"]["SessionEnd"] = [{"hooks": [managed]}]
        settings.write_text(json.dumps(original), encoding="utf-8")
        bridge.configure_hooks(settings, self.state, True)
        bridge.configure_hooks(settings, self.state / "new-state", True)
        summary = bridge.configure_hooks(settings, self.state, False)
        self.assertFalse(summary["hooksInstalled"])
        self.assertTrue(summary["changed"])
        self.assertEqual(json.loads(settings.read_bytes()), retained)
        before = settings.read_bytes()
        self.assertFalse(bridge.configure_hooks(settings, self.state, False)["changed"])
        self.assertEqual(before, settings.read_bytes())

    def test_hook_remove_with_a_missing_settings_file_creates_nothing(self):
        settings = self.state / "missing" / "settings.json"
        result = self.hook_cli("--uninstall-hooks", settings)
        self.assertEqual((result.returncode, result.stderr), (0, ""))
        self.assertFalse(json.loads(result.stdout)["changed"])
        self.assertFalse(settings.parent.exists())

    def test_malformed_settings_are_not_replaced(self):
        settings = self.state / "settings.json"
        for content in ('{broken', '[]', '{"hooks":[]}', '{"hooks":{"Stop":"invalid"}}'):
            settings.write_text(content, encoding="utf-8")
            result = self.hook_cli("--install-hooks", settings)
            self.assertEqual(result.returncode, 1)
            self.assertIn("error", json.loads(result.stderr))
            self.assertEqual(settings.read_text(encoding="utf-8"), content)

    def test_management_arguments_are_mutually_exclusive_and_cannot_take_an_event(self):
        settings = self.state / "settings.json"
        for extra in (("--uninstall-hooks",), ("Stop",)):
            result = self.hook_cli("--install-hooks", settings, *extra)
            self.assertEqual(result.returncode, 1)
            self.assertFalse(settings.exists())

    def test_parallel_hook_installs_leave_one_command_per_event(self):
        settings = self.state / "settings.json"
        with concurrent.futures.ThreadPoolExecutor(max_workers=5) as pool:
            results = list(pool.map(lambda _: self.hook_cli("--install-hooks", settings), range(6)))
        self.assertTrue(all(result.returncode == 0 for result in results))
        installed = json.loads(settings.read_bytes())["hooks"]
        self.assertTrue(all(len(groups) == 1 for groups in installed.values()))

    def test_hook_install_preserves_settings_changed_by_an_external_writer(self):
        settings = self.state / "settings.json"
        settings.write_bytes(b'{"keep":"original"}\n')
        command = bridge.hook_command

        def concurrent_change(*args, **kwargs):
            settings.write_bytes(b'{"keep":"external-change"}\n')
            return command(*args, **kwargs)

        with patch.object(bridge, "hook_command", side_effect=concurrent_change):
            with self.assertRaisesRegex(ValueError, "changed during setup"):
                bridge.configure_hooks(settings, self.state, True)
        self.assertEqual(b'{"keep":"external-change"}\n', settings.read_bytes())

    def test_notifications_reject_nonstring_session_ids_without_changing_status(self):
        self.event("PreToolUse")
        before = (self.state / "status.json").read_bytes()
        for session_id in (42, False, [], {}):
            result = self.live_notification({"hook_event_name": "Notification", "notification_type": "permission_prompt",
                                             "session_id": session_id})
            self.assertEqual((result.returncode, result.stdout, result.stderr), (0, "", ""))
            self.assertEqual(before, (self.state / "status.json").read_bytes())
        records = (self.state / "bridge-diagnostics.jsonl").read_text(encoding="utf-8").splitlines()
        self.assertEqual(["invalid_session"] * 4, [json.loads(record)["code"] for record in records])

    def test_legacy_bridge_invocations_are_replaced_inside_mixed_nested_groups(self):
        legacy = (
            "python ./workbuddy_bridge.py Stop",
            r"py -3 C:\pets\workbuddy_bridge.py SessionStart",
            r'"C:\Programs\Python\pythonw.exe" "C:\pets with spaces\workbuddy_bridge.py" Notification --expected-cwd "C:\old project"',
            '"./workbuddy_bridge.py" Stop --state-dir "./state"',
            "python3.11 -X utf8 -W ignore workbuddy_bridge.py FutureEvent --old-option legacy",
        )
        foreign = (
            'echo "workbuddy_bridge.py" Stop',
            'python -c "print(\'workbuddy_bridge.py Stop\')"',
            'py -3 "./other_workbuddy_bridge.py" Stop',
            "python ./other.py ./workbuddy_bridge.py Stop",
            "python workbuddy_bridge.py Stop && echo preserve-this-command",
        )
        for command in legacy:
            with self.subTest(command=command):
                self.assertTrue(bridge.is_bridge_command(command))
        for command in foreign:
            with self.subTest(command=command):
                self.assertFalse(bridge.is_bridge_command(command))
        settings = self.state / "settings.json"
        retained = {"keep": 1, "hooks": {"Stop": [{"matcher": "custom", "hooks": [
            {"hooks": [{"type": "command", "command": command} for command in foreign]},
        ]}]}}
        original = json.loads(json.dumps(retained))
        original["hooks"]["Stop"][0]["hooks"][0]["hooks"].extend(
            {"type": "command", "command": command} for command in legacy)
        settings.write_text(json.dumps(original), encoding="utf-8")
        bridge.configure_hooks(settings, self.state, True)
        installed = json.loads(settings.read_bytes())
        self.assertEqual(retained["hooks"]["Stop"][0], installed["hooks"]["Stop"][0])
        bridge.configure_hooks(settings, self.state, False)
        self.assertEqual(retained, json.loads(settings.read_bytes()))


if __name__ == "__main__":
    unittest.main(verbosity=2)
