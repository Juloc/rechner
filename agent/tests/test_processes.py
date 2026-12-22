"""Tests fuer /v1/host/processes und die CPU-Werte je Kern (agent 0.14.0): das Parsen von /proc mit Text aus Dateien, kein echtes /proc, keine Wartezeit."""
import importlib.util
import json
import os
import shutil
import tempfile
import unittest

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
spec = importlib.util.spec_from_file_location("rechner_agent_processes_under_test", os.path.join(ROOT, "rechner-agent.py"))
agent = importlib.util.module_from_spec(spec)
spec.loader.exec_module(agent)

# eine Zeile wie der Kernel sie schreibt; Feld 14/15 = utime/stime, 19 = nice, 20 = Threads, 22 = Start, 24 = rss
def stat_line(pid, comm, state="S", ppid=1, utime=0, stime=0, nice=0, threads=1, start=1000, rss=10):
    rest = [state, ppid, 0, 0, 0, -1, 0, 0, 0, 0, 0, utime, stime, 0, 0, 20, nice, threads, 0, start, 4096, rss, 18446744073709551615]
    return "%d (%s) %s\n" % (pid, comm, " ".join(str(x) for x in rest))


def make_proc(root, procs, cpu_lines=None, btime=1700000000):
    os.makedirs(root, exist_ok=True)
    with open(os.path.join(root, "stat"), "w") as f:
        f.write("\n".join(cpu_lines or ["cpu  100 0 100 800 0 0 0 0 0 0", "cpu0 50 0 50 400 0 0 0 0 0 0", "cpu1 50 0 50 400 0 0 0 0 0 0"]) + "\nbtime %d\n" % btime)
    for pid, p in procs.items():
        d = os.path.join(root, str(pid))
        os.makedirs(d, exist_ok=True)
        with open(os.path.join(d, "stat"), "w") as f:
            f.write(stat_line(pid, p.get("comm", "x"), **p.get("stat", {})))
        with open(os.path.join(d, "status"), "w") as f:
            f.write("Name:\tx\nUmask:\t0022\nUid:\t%d\t%d\t%d\t%d\n" % ((p.get("uid", 0),) * 4))
        with open(os.path.join(d, "cmdline"), "wb") as f:
            f.write(p.get("cmdline", b""))


class ParseTests(unittest.TestCase):
    def test_a_stat_line_is_read(self):
        r = agent.parse_proc_stat(stat_line(42, "nginx", "S", ppid=7, utime=30, stime=12, nice=-5, threads=4, start=500, rss=77))
        self.assertEqual((r["name"], r["state"], r["ppid"], r["ticks"], r["nice"], r["threads"], r["start"], r["rss"]), ("nginx", "S", 7, 42, -5, 4, 500, 77))

    def test_a_name_with_spaces_and_brackets_does_not_shift_the_fields(self):
        r = agent.parse_proc_stat(stat_line(5, "a) (b c", "R", ppid=9, utime=1, stime=2))
        self.assertEqual((r["name"], r["state"], r["ppid"], r["ticks"]), ("a) (b c", "R", 9, 3))

    def test_broken_lines_give_none(self):
        for text in ("", "12 no brackets S 1", "1 (x) S 1 2", "1 (x) S notanumber " + "0 " * 30):
            self.assertIsNone(agent.parse_proc_stat(text), text)

    def test_the_uid_comes_from_status(self):
        self.assertEqual(agent.parse_uid("Name:\tx\nUid:\t1000\t1000\t1000\t1000\n"), 1000)
        self.assertIsNone(agent.parse_uid("Name:\tx\n"))


class CpuTests(unittest.TestCase):
    def test_cpu_times_busy_is_total_without_idle_and_iowait(self):
        with tempfile.TemporaryDirectory() as d:
            make_proc(d, {}, ["cpu  10 0 10 70 10 0 0 0 0 0", "cpu0 10 0 10 70 10 0 0 0 0 0", "cpuinfo-not-a-core 1 2 3 4"])
            t = agent.read_cpu_times(d)
        self.assertEqual(t, {"cpu": (20, 100), "cpu0": (20, 100)})

    def test_percent_between_two_readings(self):
        self.assertEqual(agent.cpu_percent((20, 100), (60, 200)), 40.0)
        self.assertEqual(agent.cpu_percent((20, 100), (20, 100)), 0.0)        # kein Fortschritt
        self.assertEqual(agent.cpu_percent((50, 100), (40, 200)), 0.0)        # ein Zaehler ging zurueck: nie negativ
        self.assertEqual(agent.cpu_percent((0, 0), (500, 100)), 100.0)        # nie ueber 100

    def test_per_core_values_over_a_window(self):
        agent._core_last.update(at=0.0, times=None)
        with tempfile.TemporaryDirectory() as d:
            make_proc(d, {}, ["cpu  100 0 100 800 0 0 0 0 0 0", "cpu0 50 0 50 400 0 0 0 0 0 0", "cpu1 50 0 50 400 0 0 0 0 0 0"])

            def sleeper(_):          # waehrend des Wartens laeuft Kern 0 voll, Kern 1 ist leer
                make_proc(d, {}, ["cpu  200 0 100 900 0 0 0 0 0 0", "cpu0 150 0 50 400 0 0 0 0 0 0", "cpu1 50 0 50 500 0 0 0 0 0 0"])
            r = agent.read_core_percents(d, sleep=sleeper)
        self.assertEqual(r["cores"], [100.0, 0.0])
        self.assertEqual(r["total"], 50.0)

    def test_a_machine_without_proc_stat_has_no_cpu_fields(self):
        agent._core_last.update(at=0.0, times=None)
        with tempfile.TemporaryDirectory() as d:
            self.assertEqual(agent.cpu_fields(d), {})

    def test_the_earlier_reading_is_the_start_of_the_next_window(self):
        with tempfile.TemporaryDirectory() as d:
            make_proc(d, {}, ["cpu  100 0 0 100 0 0 0 0 0 0", "cpu0 100 0 0 100 0 0 0 0 0 0"])
            agent._core_last.update(at=0.0, times=None)
            clock = iter([100.0, 100.0, 105.0, 105.0, 105.0, 105.0])
            agent.read_core_percents(d, sleep=lambda _: None, now=lambda: next(clock))
            make_proc(d, {}, ["cpu  200 0 0 100 0 0 0 0 0 0", "cpu0 200 0 0 100 0 0 0 0 0 0"])
            slept = []
            r = agent.read_core_percents(d, sleep=slept.append, now=lambda: 110.0)       # 10 s nach der ersten: dient als Anfang, kein Warten
        self.assertEqual(slept, [])
        self.assertEqual(r["cores"], [100.0])


class ProcessesTests(unittest.TestCase):
    def collect(self, procs_before, procs_after, **kw):
        d = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, d, True)
        make_proc(d, procs_before)

        def sleeper(_):
            shutil.rmtree(d)
            make_proc(d, procs_after)
        return agent.collect_processes(d, sleep=sleeper, clk=100, page=4096, names=lambda uid: {0: "root", 1000: "anna"}.get(uid, str(uid)), **kw)

    def test_fields_and_cpu_over_the_window(self):
        a = {1: {"comm": "init", "stat": {"ppid": 0, "utime": 10, "start": 10, "rss": 100}, "cmdline": b"/sbin/init\0splash\0"},
             20: {"comm": "busy", "uid": 1000, "stat": {"ppid": 1, "utime": 100, "state": "S", "nice": 5, "threads": 3, "start": 2000, "rss": 250}, "cmdline": b"busy\0--x\0"}}
        b = {1: a[1],
             20: {"comm": "busy", "uid": 1000, "stat": {"ppid": 1, "utime": 140, "state": "R", "nice": 5, "threads": 3, "start": 2000, "rss": 250}, "cmdline": b"busy\0--x\0"}}
        status, body = self.collect(a, b)
        self.assertEqual(status, 200)
        by = {p["pid"]: p for p in body["processes"]}
        self.assertEqual(body["processes"][0]["pid"], 20)                        # die meiste CPU zuerst
        self.assertEqual(by[20]["cpu"], 100.0)                                  # 40 Ticks bei 100/s in 0,4 s = ein ganzer Kern
        self.assertEqual(by[1]["cpu"], 0.0)
        self.assertEqual((by[20]["user"], by[20]["state"], by[20]["nice"], by[20]["threads"], by[20]["rss"]), ("anna", "R", 5, 3, 250 * 4096))
        self.assertEqual(by[20]["start"], 1700000000 + 20)
        self.assertEqual((by[1]["cmd"], by[1]["user"], by[1]["name"]), ("/sbin/init splash", "root", "init"))
        self.assertEqual((body["count"], body["truncated"], body["windowMs"]), (2, False, 400))

    def test_a_new_process_and_a_reused_pid_start_at_zero_and_a_gone_one_is_absent(self):
        a = {1: {"stat": {"utime": 5, "start": 10}}, 2: {"stat": {"utime": 1000, "start": 50}}, 3: {"stat": {"utime": 1, "start": 60}}}
        b = {1: {"stat": {"utime": 5, "start": 10}}, 2: {"stat": {"utime": 3, "start": 900}}, 4: {"stat": {"utime": 90, "start": 800}}}   # 2: neue Start-Zeit = anderer Prozess
        _, body = self.collect(a, b)
        by = {p["pid"]: p for p in body["processes"]}
        self.assertEqual(sorted(by), [1, 2, 4])
        self.assertEqual((by[2]["cpu"], by[4]["cpu"]), (0.0, 0.0))

    def test_the_command_line_and_the_name_are_capped_and_cleaned(self):
        a = {1: {"comm": "n" * 40, "cmdline": ("a" * 500 + "\0\x07b\n").encode()}}
        _, body = self.collect(a, a)
        p = body["processes"][0]
        self.assertEqual(len(p["cmd"]), agent.PROC_CMD_LIMIT)
        self.assertEqual(len(p["name"]), 40)
        self.assertTrue(all(c.isprintable() for c in p["cmd"]))

    def test_the_list_is_capped_and_says_so(self):
        a = {i: {"stat": {"utime": 0, "rss": i}} for i in range(1, 31)}
        _, body = self.collect(a, a, limit=10)
        self.assertEqual((len(body["processes"]), body["count"], body["truncated"]), (10, 30, True))
        self.assertEqual(body["processes"][0]["pid"], 30)                        # gleiche CPU: der groessere Speicher zuerst

    def test_the_answer_stays_under_the_byte_cap(self):
        a = {i: {"comm": "p" * 30, "uid": 123456, "cmdline": b"x" * 4000} for i in range(1, agent.MAX_PROCESSES + 50)}
        _, body = self.collect(a, a)
        self.assertLessEqual(len(json.dumps(body)), agent.MAX_PROCESS_BODY + 2048)
        self.assertLessEqual(len(body["processes"]), agent.MAX_PROCESSES)
        self.assertTrue(body["truncated"])

    def test_without_proc_the_path_is_unsupported(self):
        with tempfile.TemporaryDirectory() as d:
            self.assertEqual(agent.collect_processes(os.path.join(d, "nope")), (404, {"error": "unsupported"}))

    def test_a_vanished_or_broken_process_is_skipped(self):
        d = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, d, True)
        make_proc(d, {1: {}})
        os.makedirs(os.path.join(d, "9"))                                         # Ordner ohne Dateien (der Prozess ist weg)
        with open(os.path.join(d, "10"), "w") as f:                               # eine Datei mit Ziffernnamen ist kein Prozess
            f.write("x")
        _, body = agent.collect_processes(d, sleep=lambda _: None, clk=100, page=4096)
        self.assertEqual([p["pid"] for p in body["processes"]], [1])

    def test_it_needs_no_permission_word_and_no_new_capability(self):
        path, (cap, _) = "/v1/host/processes", agent.HOST_READS["/v1/host/processes"]
        self.assertEqual(cap, "sysinfo")                                           # kein neues Wort im hello
        self.assertEqual({need for p, (need, _) in agent.WRITE_ROUTES.items() if p.startswith("/v1/host/process/")}, {"processes"})      # das Wort (0.15.0) gilt nur fuer die Aktionen, nie fuers Lesen
        self.assertNotIn("processes", agent.HOST_CAPS_ALL)
        self.assertNotIn(path, agent.WRITE_ROUTES)

    def test_a_real_proc_gives_this_very_process(self):
        if not os.path.exists("/proc/self/stat"):
            self.skipTest("no /proc")
        _, body = agent.collect_processes()
        self.assertIn(os.getpid(), [p["pid"] for p in body["processes"]])


if __name__ == "__main__":
    unittest.main()
