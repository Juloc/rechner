"""Tests fuer die Prozess-Aktionen (Wort processes, agent 0.15.0): das Wort, die Pfade des Agenten und das Verb `process` des root-Helfers mit seinen Pruefungen.
Kein echtes Signal: os.kill und os.setpriority sind ersetzt, /proc ist ein Wegwerfordner (Prozesse mit Dateien stat, exe, task/)."""
import io
import json
import os
import shutil
import signal
import subprocess
import tempfile
import unittest
from unittest import mock

from test_actions import AgentActionBase, JOB, JOB2, helper, boom
from test_host import agent
from test_processes import stat_line

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
BTIME = 1700000000
CLK = os.sysconf("SC_CLK_TCK") or 100


def fake_proc(root, procs, btime=BTIME):
    """procs: {pid: {"ppid": n, "start": ticks, "exe": True|False, "tasks": [tid, ...]}}"""
    os.makedirs(root, exist_ok=True)
    with open(os.path.join(root, "stat"), "w") as f:
        f.write("cpu  1 0 1 8 0 0 0 0 0 0\nbtime %d\n" % btime)
    for pid, p in procs.items():
        d = os.path.join(root, str(pid))
        os.makedirs(os.path.join(d, "task"), exist_ok=True)
        with open(os.path.join(d, "stat"), "w") as f:
            f.write(stat_line(pid, p.get("comm", "x (y)"), state=p.get("state", "S"), ppid=p.get("ppid", 100), start=p.get("start", 5000), nice=p.get("nice", 0)))
        with open(os.path.join(d, "status"), "w") as f:
            f.write("Name:\tx\nTgid:\t%d\nPid:\t%d\n" % (p.get("tgid", pid), pid))
        if p.get("exe", True):
            os.symlink("/bin/true", os.path.join(d, "exe"))
        for tid in p.get("tasks", []):
            os.makedirs(os.path.join(d, "task", str(tid)), exist_ok=True)
            with open(os.path.join(d, "task", str(tid), "stat"), "w") as f:
                f.write(stat_line(tid, "x", ppid=p.get("ppid", 100), start=p.get("start", 5000), nice=p.get("tasknice", {}).get(tid, p.get("nice", 0))))


def seen_start(ticks=5000):
    return BTIME + ticks // CLK


class WordTests(unittest.TestCase):
    def test_the_word_is_known_to_the_agent_and_the_helper(self):
        self.assertIn("processes", agent.CONTROL_RIGHTS)
        self.assertIn("processes", helper.RIGHTS)
        self.assertEqual(agent.parse_permissions("updates\nprocesses  # beenden\nPROCESSES\nprocess\n"), {"updates", "processes"})

    def test_the_installer_knows_the_word_needs_the_helper_and_never_sets_it_by_default(self):
        script = os.path.join(ROOT, "install-agent.sh")
        env = dict(os.environ, RECHNER_INSTALL_FAKE_DESKTOP="0", RECHNER_INSTALL_FAKE_HOME="/nonexistent/home")

        def dry(*extra):
            p = subprocess.run(["sh", script, "--dry-run", "--host", "--server", "https://julos.example.org", "--code", "ABCDE-FGHIJ", *extra], capture_output=True, text=True, timeout=60, env=env)
            return p.returncode, p.stdout, p.stderr

        rc, out, err = dry("--allow", "processes")
        self.assertEqual(rc, 0, err)
        self.assertIn("add the words: processes", out)
        if "rechner-agent.service:" in out:
            self.assertIn("rechner-agent-helper.py", out)                 # das Wort braucht den root-Helfer
        rc, out, err = dry()
        self.assertEqual(rc, 0, err)
        self.assertNotIn("add the words", out)                            # ohne --allow nie ein Wort
        rc, out, _ = dry("--help")
        self.assertIn("processes", out)
        rc, out, err = dry("--allow", "processez")
        self.assertNotEqual(rc, 0)                                        # ein falsch geschriebenes Wort wird abgelehnt
        self.assertIn("processes", err + out)


class HelperProcessTests(unittest.TestCase):
    PID = 4242

    def setUp(self):
        self.tmp = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.kill = mock.Mock()                              # (pid, signal): was an den pidfd gesendet wird, uebersetzt in die Nummer
        self.prio = mock.Mock()
        self.fdpid, self.exited = {}, False

        def pidfd_open(pid):
            if not os.path.isdir(os.path.join(self.tmp, str(pid))):
                raise ProcessLookupError()
            fd = os.open(os.devnull, os.O_RDONLY)
            self.fdpid[fd] = pid
            return fd

        for m in (mock.patch.object(helper, "pidfd_open", pidfd_open), mock.patch.object(helper, "pidfd_send_signal", lambda fd, sig: self.kill(self.fdpid[fd], sig)),
                  mock.patch.object(helper, "pidfd_exited", lambda fd: self.exited), mock.patch.object(os, "setpriority", self.prio)):
            m.start()
            self.addCleanup(m.stop)
        self.procs = {self.PID: {"ppid": 100}, 100: {"ppid": 1}}
        self.rights = {"processes"}

    def make(self, extra=None):
        fake_proc(self.tmp, {**self.procs, **{int(k): v for k, v in (extra or {}).items()}})
        return helper.Helper(run=boom, sleep=lambda s: None, permissions=lambda: set(self.rights), proc=self.tmp)

    def req(self, h, **kw):
        return h.handle(dict({"verb": "process"}, **kw), lambda x: None)

    def call(self, h, op="term", **kw):
        kw.setdefault("start", seen_start())                  # der Helfer verlangt die Startzeit immer
        return self.req(h, **dict({"op": op, "pid": self.PID}, **kw))

    def refused(self, r, reason=None):
        self.assertEqual((r["ok"], r["code"]), (False, "refused"), r)
        if reason:
            self.assertEqual(r["reason"], reason)
        self.kill.assert_not_called()
        self.prio.assert_not_called()

    def test_the_verb_is_tied_to_the_word(self):
        self.assertEqual(helper.VERB_RIGHT["process"], "processes")
        self.rights = {"updates", "reboot", "services", "docker", "logs", "disks", "files-root"}
        h = self.make()
        self.assertEqual(self.call(h), {"ok": False, "code": "not_permitted"})
        self.kill.assert_not_called()

    def test_term_kill_and_renice_call_the_right_function(self):
        h = self.make()
        self.assertEqual(self.call(h, "term"), {"ok": True, "pid": self.PID})
        self.kill.assert_called_once_with(self.PID, signal.SIGTERM)  # per pidfd, nie os.kill
        self.kill.reset_mock()
        self.assertEqual(self.call(h, "kill"), {"ok": True, "pid": self.PID})
        self.kill.assert_called_once_with(self.PID, signal.SIGKILL)
        self.kill.reset_mock()
        r = self.call(h, "renice", nice=10)
        self.assertEqual((r["ok"], r["nice"]), (True, 10))
        self.prio.assert_called_once_with(os.PRIO_PROCESS, self.PID, 10)
        self.kill.assert_not_called()                        # renice sendet kein Signal

    def test_renice_reaches_every_thread_of_the_process(self):
        h = self.make({self.PID: {"ppid": 100, "tasks": [self.PID, 4243, 4244]}})
        r = self.call(h, "renice", nice=5)
        self.assertEqual((r["ok"], r["threads"]), (True, 3))
        self.assertEqual(sorted(c.args[1] for c in self.prio.call_args_list), [self.PID, 4243, 4244])
        self.assertTrue(all(c.args == (os.PRIO_PROCESS, c.args[1], 5) for c in self.prio.call_args_list))

    def test_pid_1_and_impossible_pids_are_refused(self):
        h = self.make({1: {"ppid": 0}})
        for pid in (1, 0, -1, -4242, helper.PID_MAX + 1):
            self.refused(self.call(h, "kill", pid=pid), "pid")
        for pid in ("1", 1.0, True, None, [1]):
            self.assertEqual(self.call(h, "kill", pid=pid), {"ok": False, "code": "invalid_request"}, pid)
        self.kill.assert_not_called()

    def test_the_helper_the_agent_and_their_parents_are_never_touched(self):
        me = os.getpid()
        h = self.make({me: {"ppid": 5001}, 5001: {"ppid": 5002}, 5002: {"ppid": 1}, 7000: {"ppid": 7001}, 7001: {"ppid": 1}})
        h.peer = 7000
        for pid in (me, 5001, 5002, 7000, 7001):
            for op in ("term", "kill", "renice"):
                self.refused(self.call(h, op, pid=pid, nice=5), "protected")
        self.assertTrue(self.call(h, "term")["ok"])                     # ein fremder Prozess geht weiterhin

    def test_serve_knows_no_peer_for_a_stream_that_is_no_socket(self):
        self.assertIsNone(helper.peer_pid(io.BytesIO(b"")))
        h = self.make()
        out = io.BytesIO()
        helper.serve(io.BytesIO(json.dumps({"verb": "process", "op": "term", "pid": self.PID, "start": seen_start()}).encode() + b"\n"), out, h)
        self.assertEqual(json.loads(out.getvalue().splitlines()[-1]), {"r": {"ok": True, "pid": self.PID}})
        self.assertIsNone(h.peer)

    def test_kernel_threads_are_refused(self):
        h = self.make({300: {"ppid": 2, "exe": True}, 301: {"ppid": 100, "exe": False}, 2: {"ppid": 0, "exe": False}})
        for pid in (300, 301, 2):
            self.refused(self.call(h, "kill", pid=pid), "kernel_thread")

    def test_a_bad_nice_is_refused(self):
        h = self.make()
        for nice in (-1, -20, 20, 100):
            self.refused(self.call(h, "renice", nice=nice), "nice")
        for nice in ("5", None, 1.5, True):
            self.assertEqual(self.call(h, "renice", nice=nice), {"ok": False, "code": "invalid_request"}, nice)
        self.assertEqual(self.call(h, "renice")["code"], "invalid_request")
        self.prio.assert_not_called()
        for nice in (0, 19):
            self.assertTrue(self.call(h, "renice", nice=nice)["ok"], nice)

    def test_a_wrong_start_time_is_refused_and_a_right_one_passes(self):
        h = self.make()
        self.refused(self.call(h, "kill", start=seen_start() + 3600), "start_changed")         # die Nummer gehoert einem neuen Prozess
        self.refused(self.call(h, "kill", start=seen_start() - 10), "start_changed")
        self.assertTrue(self.call(h, "kill", start=seen_start())["ok"])
        self.assertTrue(self.call(h, "kill", start=seen_start() + 1)["ok"])                 # eine Sekunde Rundung ist erlaubt
        self.assertEqual(self.call(h, "kill", start="1")["code"], "invalid_request")
        self.assertEqual(self.kill.call_count, 2)

    def test_a_missing_process_is_gone(self):
        h = self.make()
        self.assertEqual(self.call(h, "kill", pid=999999), {"ok": False, "code": "gone"})
        self.kill.side_effect = ProcessLookupError()              # ... oder er endet zwischen Pruefung und Signal
        self.assertEqual(self.call(h, "kill"), {"ok": False, "code": "gone"})
        self.prio.side_effect = ProcessLookupError()
        self.assertEqual(self.call(h, "renice", nice=3), {"ok": False, "code": "gone"})

    def test_other_errors_never_leak_their_text(self):
        h = self.make()
        self.kill.side_effect = PermissionError("secret")
        self.assertEqual(self.call(h, "term"), {"ok": False, "code": "refused", "reason": "denied"})
        self.kill.side_effect = OSError("secret")
        self.assertEqual(self.call(h, "term"), {"ok": False, "code": "failed"})

    def test_unknown_ops_and_missing_fields_are_invalid(self):
        h = self.make()
        for req in ({}, {"pid": self.PID}, {"op": "stop", "pid": self.PID}, {"op": "term"}, {"op": "kill -9", "pid": self.PID}):
            self.assertEqual(self.req(h, **req), {"ok": False, "code": "invalid_request"}, req)
        self.kill.assert_not_called()


class AgentProcessTests(AgentActionBase):
    rights = {"processes"}

    def reply(self, **r):
        self.rec.helper_reply = r

    def test_without_the_word_every_path_is_403_and_nothing_reaches_the_helper(self):
        self.rights = {"updates", "reboot", "services", "docker", "logs", "disks", "files-root"}
        for path in ("end", "kill", "renice"):
            self.assertEqual(self.post("/v1/host/process/" + path, {"pid": 4242, "nice": 5}), (403, {"error": "not_permitted", "need": "processes"}), path)
        self.nothing_ran()

    def test_each_path_sends_exactly_its_request_to_the_helper(self):
        self.reply(ok=True)
        cases = [("end", {"pid": 4242, "start": 9}, {"verb": "process", "op": "term", "pid": 4242, "start": 9}),
                 ("kill", {"pid": 4242, "start": 1700000123}, {"verb": "process", "op": "kill", "pid": 4242, "start": 1700000123}),
                 ("renice", {"pid": 4242, "nice": 10, "start": 7}, {"verb": "process", "op": "renice", "pid": 4242, "nice": 10, "start": 7})]
        for n, (path, body, request) in enumerate(cases):
            self.rec.helper.clear()
            status, res = self.post("/v1/host/process/" + path, dict(body, sneaky="x", verb="power"), job=("%032x" % (n + 1)))
            self.assertEqual(status, 200, res)
            self.assertTrue(res["ok"] and res["pid"] == 4242 and res["action"] == "process." + path)
            self.assertEqual(self.rec.helper, [request])
        self.assertEqual(res["nice"], 10)

    def test_the_agent_refuses_the_obvious_before_the_helper_hears_of_it(self):
        for pid in (1, 0, -3):
            status, res = self.post("/v1/host/process/kill", {"pid": pid, "start": 5}, job="%032x" % (pid + 10))
            self.assertEqual((status, res["error"], res["reason"]), (409, "refused", "pid"), pid)
        status, res = self.post("/v1/host/process/end", {"pid": os.getpid(), "start": 5}, job="%032x" % 99)
        self.assertEqual((status, res["error"], res["reason"]), (409, "refused", "protected"))
        self.nothing_ran()

    def test_malformed_bodies_are_400(self):
        for n, (path, body, field) in enumerate([("end", {}, "pid"), ("end", {"pid": "5"}, "pid"), ("end", {"pid": True}, "pid"), ("kill", {"pid": 5.5}, "pid"),
                                                 ("kill", {"pid": 5, "start": "x"}, "start"), ("renice", {"pid": 5, "start": 5}, "nice"), ("renice", {"pid": 5, "start": 5, "nice": -5}, "nice"),
                                                 ("renice", {"pid": 5, "start": 5, "nice": 20}, "nice"), ("renice", {"pid": 5, "start": 5, "nice": "3"}, "nice"),
                                                 ("end", {"pid": 5}, "start"), ("kill", {"pid": 5, "start": None}, "start"), ("renice", {"pid": 5, "nice": 3}, "start"),
                                                 ("end", {"pid": 5, "start": -1}, "start"), ("end", {"pid": 5, "start": True}, "start")]):
            status, res = self.post("/v1/host/process/" + path, body, job="%032x" % (n + 1))
            self.assertEqual((status, res["error"], res["field"]), (400, "invalid_request", field), (path, body))
        self.nothing_ran()

    def test_gone_and_refused_come_back_with_their_own_words(self):
        self.reply(ok=False, code="gone")
        status, res = self.post("/v1/host/process/end", {"pid": 4242, "start": 5}, job=JOB)
        self.assertEqual((status, res["error"]), (404, "gone"))
        self.reply(ok=False, code="refused", reason="kernel_thread")
        status, res = self.post("/v1/host/process/end", {"pid": 4242, "start": 5}, job="%032x" % 5)
        self.assertEqual((status, res["error"], res["reason"]), (409, "refused", "kernel_thread"))
        self.reply(ok=False, code="refused", reason="Permission denied: /root/x")                    # nie freier Text des Helfers
        self.assertEqual(self.post("/v1/host/process/end", {"pid": 4242, "start": 5}, job="%032x" % 6)[1]["reason"], "refused")
        self.reply(ok=False, code="not_permitted")
        self.assertEqual(self.post("/v1/host/process/end", {"pid": 4242, "start": 5}, job="%032x" % 7)[0], 403)
        self.rec.helper_reply = None                                                                # kein Helfer
        status, res = self.post("/v1/host/process/end", {"pid": 4242, "start": 5}, job="%032x" % 8)
        self.assertEqual((status, res["error"]), (503, "helper_unavailable"))

    def test_the_reasons_of_the_helper_go_through_as_they_are(self):
        for n, reason in enumerate(("thread", "zombie", "no_pidfd", "start_changed", "protected", "nice", "denied")):
            self.reply(ok=False, code="refused", reason=reason)
            status, res = self.post("/v1/host/process/end", {"pid": 4242, "start": 5}, job="%032x" % (n + 20))
            self.assertEqual((status, res["error"], res["reason"]), (409, "refused", reason))

    def test_the_target_of_the_job_is_the_pid(self):
        self.reply(ok=True)
        self.post("/v1/host/process/end", {"pid": 4242, "start": 5}, job=JOB)
        self.assertEqual(agent.public_jobs()["jobs"][0]["target"], "4242")

    def test_the_version_is_0_17_0(self):
        self.assertEqual(agent.AGENT_VERSION, "0.18.1")

    def test_the_paths_take_only_post(self):
        self.assertEqual(agent.host_api("GET", "/v1/host/process/end", None), (404, {"error": "unbekannt"}))      # nur POST


if __name__ == "__main__":
    unittest.main()
