"""Tests fuer die Sicherheitskorrekturen der root-Seite (Installer, root-Helfer, Zwischenablage-Helfer; docs/AGENT.md, "Security fixes of the root side").
Kein echtes Signal, kein root, kein systemd: Shell-Funktionen des Installers werden aus dem Skript geschnitten und in einer Wegwerf-Shell mit einem durchreichenden as_user
ausgefuehrt; der Helfer bekommt Wegwerf-/proc und Wegwerf-Wurzel.
"""
import os
import re
import contextlib
import importlib.util
import io
import json
import shutil
import signal
import socket
import sys
import subprocess
import tempfile
import time
import types
import unittest
from unittest import mock

import test_process_actions as tpa
from test_actions import helper

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
SCRIPT = os.path.join(ROOT, "install-agent.sh")
with open(SCRIPT, encoding="utf-8") as _f:
    SCRIPT_TEXT = _f.read()


def shell_function(name):
    """Der Text einer Shell-Funktion des Installers (von 'name() {' bis zur ersten Zeile '}')."""
    m = re.search(r"^%s\(\) \{.*?^\}" % re.escape(name), SCRIPT_TEXT, re.M | re.S)
    if not m:
        m = re.search(r"^%s\(\) \{[^\n]*\}$" % re.escape(name), SCRIPT_TEXT, re.M)
    assert m, name
    return m.group(0)


def read(path):
    with open(path, encoding="utf-8") as f:
        return f.read()


def sh(body, stdin=None, cwd=None, env=None):
    """body in `sh -eu`; as_user reicht nur durch (der Test laeuft als der Benutzer selbst, IS_ROOT=0), say schreibt auf stdout."""
    prelude = 'set -eu\nIS_ROOT=0\nas_user() { "$@"; }\nsay() { printf "%s\\n" "$*"; }\n'
    p = subprocess.run(["sh", "-c", prelude + body], input=stdin, capture_output=True, text=True, cwd=cwd, timeout=30, env=env)
    return p.returncode, p.stdout, p.stderr


class TmpCase(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, self.tmp, True)

    def p(self, *parts):
        return os.path.join(self.tmp, *parts)

    def put(self, name, data="x\n"):
        with open(self.p(name), "w") as f:
            f.write(data)
        return self.p(name)


class UserFolderWritesTests(TmpCase):                  # D1, D2
    def test_write_user_file_replaces_a_planted_link_and_never_writes_through_it(self):
        victim = self.put("victim", "secret\n")
        os.makedirs(self.p("auto"))
        os.symlink(victim, self.p("auto", "a.desktop"))
        rc, out, err = sh(shell_function("write_user_file") + '\nprintf "[Desktop Entry]\\n" | write_user_file "%s"' % self.p("auto", "a.desktop"))
        self.assertEqual(rc, 0, err)
        self.assertEqual(read(victim), "secret\n")                          # das Ziel des Links blieb unberuehrt
        self.assertFalse(os.path.islink(self.p("auto", "a.desktop")))
        self.assertEqual(read(self.p("auto", "a.desktop")), "[Desktop Entry]\n")
        self.assertEqual(os.stat(self.p("auto", "a.desktop")).st_mode & 0o777, 0o644)
        self.assertEqual(os.listdir(self.p("auto")), ["a.desktop"])                # keine Temp-Datei bleibt liegen

    def test_write_user_file_says_unchanged_for_the_same_content_and_writes_new_content(self):
        dest = self.p("d", "u.service")
        fn = shell_function("write_user_file")
        rc, out, err = sh(fn + '\nprintf "one\\n" | write_user_file "%s"\nprintf "one\\n" | write_user_file "%s"\nprintf "two\\n" | write_user_file "%s"' % (dest, dest, dest))
        self.assertEqual(rc, 0, err)
        self.assertEqual(out.count("unchanged"), 1)
        self.assertEqual(read(dest), "two\n")

    def test_a_link_with_the_same_content_is_not_called_unchanged(self):
        target = self.put("t", "same\n")
        dest = self.p("l")
        os.symlink(target, dest)
        rc, out, err = sh(shell_function("write_user_file") + '\nprintf "same\\n" | write_user_file "%s"' % dest)
        self.assertEqual(rc, 0, err)
        self.assertNotIn("unchanged", out)
        self.assertFalse(os.path.islink(dest))

    def test_install_file_as_user_replaces_a_planted_link(self):
        victim = self.put("victim", "secret\n")
        src = self.put("src.py", "print(1)\n")
        os.makedirs(self.p("app"))
        os.symlink(victim, self.p("app", "rechner-agent.py"))
        rc, out, err = sh(shell_function("install_file_as_user") + '\ninstall_file_as_user "%s" "%s"' % (src, self.p("app", "rechner-agent.py")))
        self.assertEqual(rc, 0, err)
        self.assertEqual(read(victim), "secret\n")
        self.assertFalse(os.path.islink(self.p("app", "rechner-agent.py")))
        self.assertEqual(os.stat(self.p("app", "rechner-agent.py")).st_mode & 0o777, 0o755)

    def test_root_never_touches_a_name_in_the_users_folder(self):
        """Der Installer hat kein chown/cp/rm von root auf Namen im Ordner des Benutzers mehr (nur den Ordner selbst, nie rekursiv, nie ueber einen Link)."""
        self.assertNotRegex(SCRIPT_TEXT, r"(?m)^\s*own \"")
        self.assertNotIn('cp "$t" "$dest"', SCRIPT_TEXT)
        self.assertNotRegex(SCRIPT_TEXT, r"(?m)^\s*install -m 0755 \"\$tmp/\$f\"")
        for needle in ('as_user rm -f "$auto_path/rechner-agent.desktop"', 'as_user rm -f "$unit_path"'):
            self.assertIn(needle, SCRIPT_TEXT)
        self.assertIn('chown -h "$RUN_USER":"$RUN_GROUP" "$1"', shell_function("own_dir"))


class ProcessGuardTests(unittest.TestCase):            # D3, D9: Wegwerf-/proc, pidfd und setpriority ersetzt, nie ein echtes Signal
    PID = tpa.HelperProcessTests.PID
    setUp = tpa.HelperProcessTests.setUp
    make = tpa.HelperProcessTests.make
    req = tpa.HelperProcessTests.req
    call = tpa.HelperProcessTests.call
    refused = tpa.HelperProcessTests.refused

    def test_a_thread_id_is_refused_in_every_op(self):                                        # D3
        h = self.make({4300: {"ppid": 100, "tgid": self.PID}})
        for op in ("term", "kill", "renice"):
            self.refused(self.call(h, op, pid=4300, nice=5), "thread")

    def test_a_missing_or_wrong_status_never_passes_as_a_process(self):                       # D3
        h = self.make()
        os.unlink(os.path.join(self.tmp, str(self.PID), "status"))
        self.refused(self.call(h, "kill"), "thread")

    def test_start_is_required_in_every_op(self):                                              # D9
        h = self.make()
        for op in ("term", "kill", "renice"):
            r = self.req(h, op=op, pid=self.PID, nice=5)
            self.assertEqual(r, {"ok": False, "code": "invalid_request"}, op)
            r = self.req(h, op=op, pid=self.PID, nice=5, start=None)
            self.assertEqual(r, {"ok": False, "code": "invalid_request"}, op)
        self.kill.assert_not_called()
        self.prio.assert_not_called()

    def test_the_signal_goes_through_the_pidfd_and_the_pidfd_is_closed(self):                # D9
        h = self.make()
        with mock.patch.object(os, "kill", side_effect=AssertionError("os.kill")) as plain:
            self.assertTrue(self.call(h, "kill")["ok"])
        plain.assert_not_called()
        self.kill.assert_called_once_with(self.PID, signal.SIGKILL)
        for fd in self.fdpid:
            with self.assertRaises(OSError):
                os.fstat(fd)                                                                    # geschlossen

    def test_without_pidfd_nothing_is_sent(self):                                             # D9
        h = self.make()
        with mock.patch.object(helper, "pidfd_open", side_effect=OSError(38, "x")):
            for op in ("term", "kill", "renice"):
                self.refused(self.call(h, op, nice=5), "no_pidfd")

    def test_the_pidfd_is_opened_before_any_check_so_a_new_owner_of_the_number_is_never_hit(self):
        h = self.make()
        seen = []
        real = helper.proc_stat
        with mock.patch.object(helper, "pidfd_open", side_effect=lambda pid: seen.append("open") or os.open(os.devnull, os.O_RDONLY)), \
                mock.patch.object(helper, "proc_stat", side_effect=lambda *a, **k: seen.append("check") or real(*a, **k)), \
                mock.patch.object(helper, "pidfd_send_signal", side_effect=lambda fd, sig: seen.append("send")):
            self.assertTrue(self.call(h, "term")["ok"])
        self.assertEqual(seen[0], "open")
        self.assertEqual(seen[-1], "send")

    def test_a_zombie_is_refused_as_zombie_not_as_kernel_thread(self):                       # D9
        h = self.make({4400: {"ppid": 100, "state": "Z", "exe": False}})
        for op in ("term", "kill", "renice"):
            self.refused(self.call(h, op, pid=4400, nice=5), "zombie")

    def test_a_renice_below_the_current_nice_is_refused_and_a_thread_is_never_raised(self):  # D9
        h = self.make({self.PID: {"ppid": 100, "nice": 10, "tasks": [self.PID, 4243], "tasknice": {self.PID: 10, 4243: 15}}})
        self.refused(self.call(h, "renice", nice=5), "nice")
        r = self.call(h, "renice", nice=12)
        self.assertEqual((r["ok"], r["threads"]), (True, 2))
        self.assertEqual({c.args[1]: c.args[2] for c in self.prio.call_args_list}, {self.PID: 12, 4243: 15})     # der Thread auf 15 bleibt auf 15

    def test_a_process_that_ended_meanwhile_is_not_reniced(self):                            # D9
        h = self.make()
        self.exited = True
        self.assertEqual(self.call(h, "renice", nice=5), {"ok": False, "code": "gone"})
        self.prio.assert_not_called()

    def test_the_dead_pid_2_clause_is_gone_but_pid_2_stays_refused(self):                    # D9
        self.assertNotIn("or pid == 2", read(os.path.join(ROOT, "rechner-agent-helper.py")))
        h = self.make({2: {"ppid": 0, "exe": False}})
        self.refused(self.call(h, "kill", pid=2), "kernel_thread")


class FilesProtectionTests(TmpCase):
    def setUp(self):
        super().setUp()
        self.ops = helper.FileOps(self.tmp)
        os.makedirs(self.p("etc", "rechner-agent"))
        os.makedirs(self.p("opt", "rechner-agent"))
        os.makedirs(self.p("usr", "local", "libexec", "rechner-agent"))
        os.makedirs(self.p("var", "lib", "rechner-agent"))

    def run_verb(self, verb, req):
        try:
            return getattr(self.ops, verb)(req)
        except helper.ProtectedPath:
            return {"ok": False, "code": "protected_path"}

    def test_a_folder_above_a_protected_entry_is_never_changed(self):                         # D4
        for path in ("/etc", "/opt", "/usr", "/usr/local", "/usr/local/libexec", "/var", "/var/lib", "/etc/", "//etc/./"):
            for verb, req in (("delete", {"path": path}), ("rmdir", {"path": path}), ("mkdir", {"path": path}), ("rename", {"from": path, "to": "/zz"}),
                              ("rename", {"from": "/zz", "to": path, "overwrite": True})):
                self.assertIn(self.run_verb(verb, req).get("code"), ("protected_path", "root_forbidden"), (verb, path))
        for d in ("etc/rechner-agent", "opt/rechner-agent", "usr/local/libexec/rechner-agent", "var/lib/rechner-agent"):
            self.assertTrue(os.path.isdir(self.p(d)), d)

    def test_a_link_to_a_folder_above_does_not_get_around_it(self):                           # D4
        os.makedirs(self.p("srv"))
        os.symlink(self.p("etc"), self.p("srv", "e"))
        self.assertEqual(self.run_verb("rename", {"from": "/srv/e/../etc", "to": "/zz"}).get("code"), "invalid_path")
        for verb, req in (("rename", {"from": "/etc", "to": "/srv/zz"}), ("delete", {"path": "/etc"})):
            self.assertEqual(self.run_verb(verb, req).get("code"), "protected_path")
        self.assertTrue(os.path.isdir(self.p("etc", "rechner-agent")))

    def test_the_neighbours_stay_changeable(self):                                            # D4: kein Schutz ueber das Noetige hinaus
        os.makedirs(self.p("etcetera"))
        os.makedirs(self.p("etc", "other"))
        for path in ("/etcetera", "/etc/other"):
            self.assertEqual(self.run_verb("rmdir", {"path": path}), {"ok": True}, path)
        self.assertEqual(self.run_verb("mkdir", {"path": "/etc/neu"}), {"ok": True})              # ein neuer Ordner NEBEN dem geschuetzten

    def test_docs_and_the_installer_say_that_files_root_is_root(self):                        # D4
        agent_md = read(os.path.join(ROOT, "..", "docs", "AGENT.md"))
        self.assertRegex(agent_md, r"(?i)`files-root` (is|equals) root")
        self.assertRegex(SCRIPT_TEXT, r"files-root: .*EQUALS root")


class ServiceGuardTests(unittest.TestCase):            # D5
    def setUp(self):
        self.ran = []
        self.words = {"services"}

        def run(argv, on_line, timeout):
            self.ran.append(argv)
            on_line("active")
            return 0, ["active"]
        self.h = helper.Helper(run=run, sleep=lambda s: None, permissions=lambda: set(self.words))

    def service(self, op, unit):
        return self.h.handle({"verb": "service", "op": op, "unit": unit}, lambda x: None)

    def test_the_power_units_need_the_word_reboot(self):
        for unit in ("systemd-reboot.service", "systemd-poweroff.service", "systemd-halt.service", "systemd-kexec.service", "systemd-soft-reboot.service"):
            for op in ("start", "stop", "restart"):
                self.assertEqual(self.service(op, unit), {"ok": False, "code": "not_permitted"}, (op, unit))
        self.assertEqual(self.ran, [])
        self.words = {"services", "reboot"}
        self.assertTrue(self.service("start", "systemd-reboot.service")["ok"])
        self.assertEqual(self.ran[0][:2], ["systemctl", "start"])

    def test_the_agent_and_its_helper_are_refused_for_every_op(self):
        for unit in ("rechner-agent.service", "rechner-agent-helper@1.service", "rechner-agentx.service"):
            for op in ("start", "stop", "restart"):
                self.assertEqual(self.service(op, unit), {"ok": False, "code": "protected_unit"}, (op, unit))
        self.words = {"services", "reboot"}
        self.assertEqual(self.service("start", "rechner-agent.service")["code"], "protected_unit")      # auch mit reboot
        self.assertEqual(self.ran, [])

    def test_other_services_and_look_alikes_still_work(self):
        for unit in ("nginx.service", "systemd-resolved.service", "systemd-reboot-x.service", "my-systemd-reboot.service"):
            self.assertTrue(self.service("restart", unit)["ok"], unit)


class RealPidfdTests(unittest.TestCase):
    def test_the_real_pidfd_functions_open_own_process_without_a_signal(self):
        try:
            fd = helper.pidfd_open(os.getpid())
        except OSError:
            self.skipTest("no pidfd on this machine")
        self.addCleanup(os.close, fd)
        self.assertFalse(helper.pidfd_exited(fd))
        self.assertEqual(helper.proc_tgid("/proc", os.getpid()), os.getpid())


class RealRunDeadlineTests(unittest.TestCase):         # D6: ein winziges Wegwerf-Python als Kind, kein System-Programm
    def run_child(self, code, timeout):
        lines = []
        t0 = time.monotonic()
        rc, tail = helper.real_run([sys.executable, "-c", code], lines.append, timeout)
        return rc, tail, lines, time.monotonic() - t0

    def test_a_silent_program_is_stopped_at_the_deadline(self):
        rc, tail, lines, took = self.run_child("import time; time.sleep(60)", 0.6)
        self.assertEqual((rc, lines), (-1, []))
        self.assertLess(took, 10)

    def test_a_program_that_prints_one_line_and_then_hangs_is_stopped_at_the_deadline(self):
        rc, tail, lines, took = self.run_child("import sys, time; print('eins', flush=True); sys.stdout.write('halb'); sys.stdout.flush(); time.sleep(60)", 0.8)
        self.assertEqual(rc, -1)
        self.assertEqual(lines, ["eins"])
        self.assertLess(took, 10)

    def test_a_normal_program_gives_its_lines_and_its_exit_code(self):
        rc, tail, lines, _ = self.run_child("import sys; print('a'); print('b', file=sys.stderr); sys.stdout.write('ohne Ende'); sys.exit(3)", 20)
        self.assertEqual(rc, 3)
        self.assertEqual(sorted(lines), ["a", "b", "ohne Ende"])
        self.assertEqual(lines, tail)

    def test_a_program_that_closes_its_output_but_keeps_running_is_stopped_too(self):
        rc, tail, lines, took = self.run_child("import os, time; os.close(1); os.close(2); time.sleep(60)", 0.6)
        self.assertEqual(rc, -1)
        self.assertLess(took, 15)

    def test_a_program_that_does_not_start_is_none(self):
        self.assertEqual(helper.real_run(["/nonexistent/prog"], lambda l: None, 5), (None, []))


class SendTimeoutTests(unittest.TestCase):            # D6
    def test_a_client_that_never_reads_is_dropped_and_the_action_still_runs_to_the_end(self):
        a, b = socket.socketpair()
        self.addCleanup(a.close)
        self.addCleanup(b.close)
        a.setsockopt(socket.SOL_SOCKET, socket.SO_SNDBUF, 4096)
        ran = []

        def run(argv, on_line, timeout):
            for n in range(400):
                on_line("zeile %d " % n + "x" * 200)          # weit mehr, als in den Socket-Puffer passt
            ran.append(argv)
            return 0, ["ok"]
        h = helper.Helper(run=run, sleep=lambda s: None, permissions=lambda: {"updates"}, agent_uid=os.getuid())
        b.sendall(b'{"verb":"apt.refresh"}\n')
        t0 = time.monotonic()
        rfile, wfile = a.makefile("rb"), a.makefile("wb", buffering=0)
        helper.serve(rfile, wfile, h, send_timeout=0.3)
        self.assertEqual(len(ran), 1)                           # die Aktion lief zu Ende
        self.assertLess(time.monotonic() - t0, 20)              # und der Helfer haengt nicht fuer immer

    def test_a_reading_client_gets_every_line_and_the_result(self):
        a, b = socket.socketpair()
        self.addCleanup(a.close)
        self.addCleanup(b.close)
        h = helper.Helper(run=lambda argv, on_line, t: (on_line("fertig"), (0, ["fertig"]))[1], sleep=lambda s: None, permissions=lambda: {"updates"}, agent_uid=os.getuid())
        b.sendall(b'{"verb":"apt.refresh"}\n')
        helper.serve(a.makefile("rb"), a.makefile("wb", buffering=0), h, send_timeout=2, require_peer=True)
        a.shutdown(socket.SHUT_WR)
        got = b""
        b.settimeout(2)
        while True:
            chunk = b.recv(4096)
            if not chunk:
                break
            got += chunk
        msgs = [json.loads(l) for l in got.splitlines()]
        self.assertEqual(msgs[0], {"p": "fertig"})
        self.assertTrue(msgs[-1]["r"]["ok"])

    def test_write_all_times_out_without_a_reader(self):
        a, b = socket.socketpair()
        self.addCleanup(a.close)
        self.addCleanup(b.close)
        with self.assertRaises(TimeoutError):
            helper.write_all(a.fileno(), b"x" * 50_000_000, 0.2)


class FolderAndReadTests(TmpCase):                    # D7, D8
    def setUp(self):
        super().setUp()
        self.ops = helper.FileOps(self.tmp)
        os.makedirs(self.p("x"))

    def test_a_folder_that_is_not_the_checked_one_is_refused_by_every_changing_verb(self):   # D7
        with open(self.p("x", "f"), "w") as f:
            f.write("1")
        real = os.readlink
        swapped = lambda path, *a, **k: "/somewhere/else" if str(path).startswith(helper.FD_DIR) else real(path, *a, **k)     # noqa: E731
        h = helper.Helper(permissions=lambda: {"files-root"}, fs_root=self.tmp)
        with mock.patch.object(os, "readlink", swapped):
            for verb, req in (("create", {"path": "/x/.rechner-0123456789ab.part"}), ("write", {"path": "/x/.rechner-0123456789ab.part", "offset": 0, "data": "eA=="}),
                              ("delete", {"path": "/x/f"}), ("rmdir", {"path": "/x"}), ("mkdir", {"path": "/x/n"}), ("rename", {"from": "/x/f", "to": "/x/g"})):
                self.assertEqual(h.handle(dict(req, verb="files." + verb), lambda x: None), {"ok": False, "code": "path_changed"}, verb)
        self.assertEqual(sorted(os.listdir(self.p("x"))), ["f"])
        self.assertTrue(h.handle({"verb": "files.rename", "from": "/x/f", "to": "/x/g"}, lambda x: None)["ok"])           # ohne Austausch geht es

    def test_no_descriptor_is_left_open_after_a_refusal(self):                                 # D7
        before = len(os.listdir("/proc/self/fd"))
        with mock.patch.object(os, "readlink", return_value="/else"):
            for _ in range(20):
                with self.assertRaises(helper.PathChanged):
                    self.ops._dirfd("/x", "n")
        self.assertEqual(len(os.listdir("/proc/self/fd")), before)

    def test_a_replaced_file_never_keeps_setuid_or_setgid(self):                               # D7
        dst = self.p("x", "prog")
        with open(dst, "w") as f:
            f.write("old")
        os.chmod(dst, 0o6755)
        if os.stat(dst).st_mode & 0o6000 != 0o6000:
            self.skipTest("this file system keeps no setuid bit")
        r = self.ops.create({"path": "/x/.rechner-0123456789ab.part"})
        self.assertTrue(r["ok"], r)
        self.assertTrue(self.ops.write({"path": "/x/.rechner-0123456789ab.part", "offset": 0, "data": "bmV3"})["ok"])
        self.assertTrue(self.ops.rename({"from": "/x/.rechner-0123456789ab.part", "to": "/x/prog", "overwrite": True})["ok"])
        self.assertEqual(read(dst), "new")
        self.assertEqual(stat_mode(dst), 0o755)

    def test_read_opens_a_regular_file_through_the_path_descriptor(self):                      # D8
        with open(self.p("x", "f"), "wb") as f:
            f.write(b"hello")
        os.symlink(self.p("x", "f"), self.p("x", "l"))
        opened = []
        real = os.open

        def spy(path, flags, *a, **k):
            opened.append((str(path), flags))
            return real(path, flags, *a, **k)
        with mock.patch.object(os, "open", spy):
            r = self.ops.read({"path": "/x/l", "offset": 1, "length": 3})
        self.assertEqual((r["ok"], r["n"], r["size"]), (True, 3, 5))
        first, second = opened[0], opened[1]
        self.assertTrue(first[1] & os.O_PATH)                                                   # erst nur O_PATH
        self.assertTrue(second[0].startswith("/proc/self/fd/"))                                 # dann ueber den Deskriptor, nicht ueber den Namen
        self.assertEqual([o for o in opened if o[0].endswith("/l") and not o[1] & os.O_PATH], [])

    def test_a_fifo_is_never_opened_by_read(self):                                             # D8
        fifo = self.p("x", "fifo")
        os.mkfifo(fifo)
        opened = []
        real = os.open

        def spy(path, flags, *a, **k):
            opened.append((str(path), flags))
            return real(path, flags, *a, **k)
        with mock.patch.object(os, "open", spy):
            self.assertEqual(self.ops.read({"path": "/x/fifo", "offset": 0, "length": 10}), {"ok": False, "code": "not_a_file"})
        self.assertEqual([o for o in opened if o[0] == fifo and not o[1] & os.O_PATH], [])
        self.assertEqual([o for o in opened if o[0].startswith("/proc/self/fd/")], [])
        self.assertEqual(self.ops.read({"path": "/x", "offset": 0, "length": 10})["code"], "not_a_file")
        self.assertEqual(self.ops.read({"path": "/x/none", "offset": 0, "length": 10})["code"], "not_found")


def stat_mode(path):
    import stat as st
    return st.S_IMODE(os.stat(path).st_mode)


class HelperUnitTests(unittest.TestCase):
    def unit(self, words=""):
        body = ('RUN_USER=$(id -un)\nHELPER_PYTHON=/usr/bin/python3\nHELPER_FILE=/usr/local/libexec/rechner-agent/rechner-agent-helper.py\nWORDS="%s"\n'
                'has_word() { case " $WORDS " in *" $1 "*) return 0 ;; *) return 1 ;; esac; }\n' % words + shell_function("agent_uid") + "\n" + shell_function("helper_service_unit_text") + "\nhelper_service_unit_text")
        rc, out, err = sh(body)
        self.assertEqual(rc, 0, err)
        return out

    def test_the_helper_runs_with_the_system_python_in_isolated_mode(self):                   # D10
        out = self.unit()
        self.assertIn("ExecStart=/usr/bin/python3 -I /usr/local/libexec/rechner-agent/rechner-agent-helper.py --agent-uid %d" % os.getuid(), out)
        self.assertNotIn("$PYTHON", SCRIPT_TEXT.split("helper_service_unit_text() {")[1].split("\n}\n")[0])


def dry(*args, path_prefix=None):
    env = dict(os.environ, RECHNER_INSTALL_FAKE_DESKTOP="0")
    if path_prefix:
        env["PATH"] = path_prefix + os.pathsep + env["PATH"]
    with tempfile.TemporaryDirectory() as cwd:
        env["RECHNER_INSTALL_FAKE_HOME"] = os.path.join(cwd, "home")
        p = subprocess.run(["sh", SCRIPT, "--dry-run", *args], capture_output=True, text=True, cwd=cwd, timeout=60, env=env)
        return p.returncode, p.stdout, p.stderr


class UserAccountTests(TmpCase):                      # D11
    def test_root_is_refused_as_the_user_in_every_form(self):
        for kind in ("--host", "--desktop"):
            rc, out, err = dry(kind, "--user", "root", "--server", "https://julos.example.org", "--code", "ABCDE-FGHIJ")
            self.assertNotEqual(rc, 0, kind)
            self.assertIn("never runs as root", err)
        fake = self.p("bin")
        os.makedirs(fake)
        with open(os.path.join(fake, "id"), "w") as f:
            f.write('#!/bin/sh\nif [ "$1" = -u ] && [ "$2" = fakeroot ]; then echo 0; else exec /usr/bin/id "$@"; fi\n')
        os.chmod(os.path.join(fake, "id"), 0o755)
        rc, out, err = dry("--host", "--user", "fakeroot", "--server", "https://julos.example.org", path_prefix=fake)
        self.assertNotEqual(rc, 0)
        self.assertIn("user id 0", err)
        rc, out, err = dry("--host", "--user", "jagent", "--server", "https://julos.example.org")
        self.assertEqual(rc, 0, err)

    def test_created_by_us_needs_the_name_on_a_line_of_its_own(self):
        etc = self.p("etc")
        os.makedirs(etc)
        fn = shell_function("created_by_us")
        check = lambda name: sh('ETC_DIR="%s"\n%s\ncreated_by_us "%s"' % (etc, fn, name))[0] == 0      # noqa: E731
        self.assertFalse(check("rechner-agent"))                                            # keine Datei
        with open(os.path.join(etc, ".created-user"), "w") as f:
            f.write("rechner-agent\nother\n")
        self.assertTrue(check("rechner-agent"))
        self.assertTrue(check("other"))
        self.assertFalse(check("rechner"))                                                  # kein Teilstring
        self.assertFalse(check("www-data"))
        with open(os.path.join(etc, ".created-user"), "w") as f:
            f.write("myXagent\nmy.agent2\n")
        self.assertFalse(check("my.agent"))                                                 # der Punkt im Namen ist kein Joker (grep -F)
        with open(os.path.join(etc, ".created-user"), "a") as f:
            f.write("my.agent\n")
        self.assertTrue(check("my.agent"))

    def test_uninstall_leaves_the_folder_of_an_account_the_script_did_not_make(self):
        rc, out, err = dry("--host", "--uninstall", "--user", "dpkg")                         # /var/lib/dpkg gibt es, ein .created-user mit diesem Namen nicht
        self.assertEqual(rc, 0, err)
        self.assertNotIn("remove /var/lib/dpkg (", out)
        self.assertNotIn("userdel", out)
        self.assertIn("/var/lib/dpkg stays", out)
        self.assertIn("only the agent's own token and log go", out)

    def test_the_installer_never_chowns_a_folder_it_did_not_make(self):
        body = SCRIPT_TEXT.split("install_files() {")[1].split("\ninstall_permissions() {")[0]
        self.assertIn('if [ "$HOME_OURS" = 1 ]; then own_dir "$RUN_HOME"', body)
        self.assertNotIn("chown -R", body)


class PeerUidTests(unittest.TestCase):                # D12
    def ask(self, agent_uid):
        a, b = socket.socketpair()                    # beide Enden gehoeren diesem Benutzer: SO_PEERCRED nennt seine Nummer
        self.addCleanup(a.close)
        self.addCleanup(b.close)
        ran = []
        h = helper.Helper(run=lambda argv, on_line, t: (ran.append(argv), (0, ["ok"]))[1], sleep=lambda s: None, permissions=lambda: {"updates"}, agent_uid=agent_uid)
        b.sendall(b'{"verb":"apt.refresh"}\n')
        helper.serve(a.makefile("rb"), a.makefile("wb", buffering=0), h, send_timeout=2, require_peer=True)
        a.shutdown(socket.SHUT_WR)
        b.settimeout(2)
        got = b""
        while True:
            chunk = b.recv(4096)
            if not chunk:
                break
            got += chunk
        return [json.loads(l) for l in got.splitlines()][-1]["r"], ran

    def test_the_agents_own_uid_is_served(self):
        r, ran = self.ask(os.getuid())
        self.assertTrue(r["ok"])
        self.assertEqual(len(ran), 1)

    def test_another_uid_is_refused_before_anything_is_read_or_run(self):
        r, ran = self.ask(os.getuid() + 1)
        self.assertEqual(r, {"ok": False, "code": "peer_refused"})
        self.assertEqual(ran, [])

    def test_without_a_configured_uid_every_connection_is_refused(self):
        r, ran = self.ask(None)
        self.assertEqual(r, {"ok": False, "code": "peer_refused"})
        self.assertEqual(ran, [])

    def test_a_stream_that_is_no_socket_has_no_credentials(self):                              # Tests mit BytesIO bleiben moeglich
        self.assertIsNone(helper.peer_cred(io.BytesIO(b"")))

    def test_the_unit_names_the_uid_and_the_argument_is_strict(self):
        self.assertEqual(helper.parse_agent_uid(["--agent-uid", "1234"]), 1234)
        for bad in ([], ["--agent-uid"], ["--agent-uid", "-1"], ["--agent-uid", "12x"], ["--agent-uid", ""], ["--agent-uid", "1", "x"], ["1234"], ["--agent-uid", "\u0661"]):
            self.assertIsNone(helper.parse_agent_uid(bad), bad)
        body = SCRIPT_TEXT.split("install_helper() {")[1].split("\n}\n")[0]
        self.assertIn("agent_uid", body)
        self.assertIn("0|*[!0-9]*) die", body)                                                   # keine Nummer oder root: kein Helfer


class MigrationCopyTests(TmpCase):                    # D13
    def setUp(self):
        super().setUp()
        import pwd
        self.me = pwd.getpwuid(os.getuid()).pw_name
        self.src = self.put("old.json", '{"token":"t"}\n')
        os.chmod(self.src, 0o600)
        self.dest = self.p("new", "rechner", "agent.json")

    def migrate(self, src, owner=None):
        body = ('PYTHON=%s\nLEGACY_USER=%s\nwarn() { printf "warning: %%s\\n" "$*" >&2; }\n' % (shutil.which("python3"), owner or self.me)
                + shell_function("legacy_read") + "\n" + shell_function("migrate_token") + '\nmigrate_token "%s" "%s"' % (src, self.dest))
        return sh(body)

    def test_a_plain_file_of_the_legacy_user_is_copied_private(self):
        rc, out, err = self.migrate(self.src)
        self.assertEqual(rc, 0, err)
        self.assertEqual(read(self.dest), '{"token":"t"}\n')
        self.assertEqual(stat_mode(self.dest), 0o600)

    def test_a_link_as_the_source_is_refused_and_nothing_is_copied(self):
        link = self.p("link.json")
        os.symlink(self.src, link)
        rc, out, err = self.migrate(link)
        self.assertEqual(rc, 0)
        self.assertIn("NOT copied", err)
        self.assertFalse(os.path.exists(self.dest))

    def test_a_link_in_the_path_of_the_source_is_refused(self):
        os.makedirs(self.p("real"))
        os.replace(self.src, self.p("real", "old.json"))
        os.symlink(self.p("real"), self.p("viaLink"))
        rc, out, err = self.migrate(self.p("viaLink", "old.json"))
        self.assertIn("NOT copied", err)
        self.assertFalse(os.path.exists(self.dest))

    def test_a_file_of_another_owner_or_a_directory_or_an_unknown_account_is_refused(self):
        for src, owner in ((self.src, "root" if self.me != "root" else "daemon"), (self.p(), None), (self.src, "no-such-account-xyz"), (self.p("missing"), None)):
            if os.path.exists(self.dest):
                os.unlink(self.dest)
            rc, out, err = self.migrate(src, owner)
            self.assertIn("NOT copied", err, (src, owner))
            self.assertFalse(os.path.exists(self.dest), (src, owner))

    def test_the_desktop_copy_refuses_a_link_and_copies_a_plain_file_private(self):
        body = ('RUN_USER=%s\nwarn() { printf "warning: %%s\\n" "$*" >&2; }\n' % self.me + shell_function("desk_migrate_token") + '\ndesk_migrate_token "SRC" "DST"')
        link = self.p("l.json")
        os.symlink(self.src, link)
        rc, out, err = sh(body.replace("SRC", link).replace("DST", self.dest))
        self.assertIn("NOT copied", err)
        self.assertFalse(os.path.exists(self.dest))
        rc, out, err = sh(body.replace("SRC", self.src).replace("DST", self.dest))
        self.assertEqual((rc, read(self.dest), stat_mode(self.dest)), (0, '{"token":"t"}\n', 0o600))

    def test_the_installer_has_no_recursive_chown_left(self):
        self.assertNotIn("chown -R", SCRIPT_TEXT)
        self.assertNotIn("cp \"$1\" \"$2\"\n  chmod", shell_function("migrate_token"))


class PermissionsFileAndDownloadTests(TmpCase):       # D14, D15
    def test_a_last_line_without_newline_gets_one_before_a_word_is_added(self):                # D14
        f = self.put("permissions", "updates\nwol nas aa:bb:cc:dd:ee:ff")
        fn = shell_function("ensure_final_newline")
        rc, out, err = sh(fn + '\nensure_final_newline "%s"\nprintf "%%s\\n" logs >> "%s"' % (f, f))
        self.assertEqual(rc, 0, err)
        self.assertEqual(read(f), "updates\nwol nas aa:bb:cc:dd:ee:ff\nlogs\n")
        rc, out, err = sh(fn + '\nensure_final_newline "%s"' % f)                              # mit Zeilenende: nichts aendert sich
        self.assertEqual(read(f), "updates\nwol nas aa:bb:cc:dd:ee:ff\nlogs\n")
        empty = self.put("empty", "")
        sh(fn + '\nensure_final_newline "%s"' % empty)
        self.assertEqual(read(empty), "")                                                       # eine leere Datei bekommt keine leere Zeile
        self.assertIn('ensure_final_newline "$ETC_DIR/permissions"\n  for w in $WORDS', SCRIPT_TEXT)

    def wget_case(self, size):
        os.makedirs(self.p("bin"))
        fake = os.path.join(self.p("bin"), "wget")
        with open(fake, "w") as f:
            f.write('#!/bin/sh\nwhile [ $# -gt 0 ]; do if [ "$1" = -O ]; then out=$2; fi; shift; done\nhead -c %d /dev/zero > "$out"\n' % size)
        os.chmod(fake, 0o755)
        dest = self.p("dl")
        env = dict(os.environ, PATH=self.p("bin") + os.pathsep + os.environ["PATH"])
        body = 'FETCH=wget\nwarn() { printf "warning: %s\\n" "$*" >&2; }\n' + shell_function("fetch") + '\nMAX_DOWNLOAD=2097152\nfetch "https://server.example.org/x" "' + dest + '"'
        rc, out, err = sh(body, env=env)
        return rc, err, dest

    def test_a_wget_download_over_the_limit_is_refused_and_removed(self):                      # D15
        rc, err, dest = self.wget_case(2097153)
        self.assertNotEqual(rc, 0)
        self.assertIn("larger than", err)
        self.assertFalse(os.path.exists(dest))

    def test_a_wget_download_at_the_limit_is_kept(self):
        rc, err, dest = self.wget_case(2097152)
        self.assertEqual(rc, 0, err)
        self.assertEqual(os.path.getsize(dest), 2097152)


class ClipScanTests(TmpCase):                         # D16: rechner-clip.py mit einem Platzhalter fuer gi (ohne Anzeige, ohne GTK)
    def setUp(self):
        super().setUp()
        repo = types.ModuleType("gi.repository")
        for name in ("Gtk", "Gdk", "GdkPixbuf", "GLib"):
            setattr(repo, name, mock.MagicMock(name=name))
        gi = types.ModuleType("gi")
        gi.require_version = lambda *a: None
        gi.repository = repo
        patches = [mock.patch.dict(sys.modules, {"gi": gi, "gi.repository": repo}), mock.patch.dict(os.environ, {"HOME": self.tmp}), mock.patch("ctypes.CDLL", mock.MagicMock())]
        for m in patches:
            m.start()
            self.addCleanup(m.stop)
        spec = importlib.util.spec_from_file_location("rechner_clip_under_test", os.path.join(ROOT, "rechner-clip.py"))
        self.clip = importlib.util.module_from_spec(spec)
        with contextlib.redirect_stdout(io.StringIO()):
            spec.loader.exec_module(self.clip)
        self.repo = repo
        self.clip.print = lambda *a, **k: None            # kein Rauschen im Testlauf

    def test_the_timer_is_started_once_and_scan_always_asks_for_the_next_round(self):
        self.repo.GLib.timeout_add.assert_called_once_with(300, self.clip.scan)
        for broken in ("scan_images", "scan_files", "scan_pull"):
            with mock.patch.object(self.clip, broken, side_effect=RuntimeError("boom")):
                self.assertIs(self.clip.scan(), True, broken)
        for broken in ("scan_images", "scan_files", "scan_pull"):                          # und eine kaputte Suche haelt die anderen nicht auf
            names = ("scan_images", "scan_files", "scan_pull")
            mocks = {n: mock.patch.object(self.clip, n) for n in names}
            started = {n: m.start() for n, m in mocks.items()}
            try:
                started[broken].side_effect = OSError("x")
                self.clip.scan()
                for n in names:
                    started[n].assert_called_once_with()
            finally:
                for m in mocks.values():
                    m.stop()

    def test_an_entry_that_vanishes_does_not_stop_the_others(self):
        up = self.clip.UP
        for n in ("a.png", "b.png", "c.png"):
            with open(os.path.join(up, n), "wb") as f:
                f.write(b"x")
        real = os.path.getmtime
        def mtime(path):                                   # noqa: E306
            if str(path).endswith("a.png"):
                raise FileNotFoundError(path)              # weg zwischen Auflisten und Lesen
            return real(path)
        self.repo.GdkPixbuf.Pixbuf.new_from_file.side_effect = lambda f: mock.MagicMock(get_width=lambda: 1, get_height=lambda: 1)
        with mock.patch("os.path.getmtime", mtime):
            self.assertIs(self.clip.scan(), True)
        self.assertTrue(os.path.exists(os.path.join(up, "b.png.ok")))
        self.assertTrue(os.path.exists(os.path.join(up, "c.png.ok")))
        self.assertFalse(os.path.exists(os.path.join(up, "a.png.ok")))

    def test_files_and_pull_entries_that_vanish_are_skipped(self):
        d1, d2 = os.path.join(self.clip.FILES, "id1"), os.path.join(self.clip.FILES, "id2")
        for d in (d1, d2):
            os.makedirs(d)
            with open(os.path.join(d, "f.txt"), "w") as f:
                f.write("x")
        for n in ("1.req", "2.req"):
            with open(os.path.join(self.clip.PULL, n), "w") as f:
                f.write("")
        real = os.path.getmtime
        def mtime(path):                                   # noqa: E306
            if str(path).endswith(("id1", "1.req")):
                raise PermissionError(path)
            return real(path)
        self.clip.clip.wait_for_image.return_value = None
        with mock.patch("os.path.getmtime", mtime):
            self.assertIs(self.clip.scan(), True)
        self.assertTrue(os.path.exists(os.path.join(d2, ".ok")))
        self.assertTrue(os.path.exists(os.path.join(self.clip.PULL, "2.none")))
        self.assertFalse(os.path.exists(os.path.join(d1, ".ok")))

    def test_an_error_file_that_cannot_be_written_does_not_end_the_round(self):
        self.repo.GdkPixbuf.Pixbuf.new_from_file.side_effect = RuntimeError("kein Bild")
        with open(os.path.join(self.clip.UP, "bad.png"), "wb") as f:
            f.write(b"x")
        with open(os.path.join(self.clip.UP, "good.png"), "wb") as f:
            f.write(b"x")
        real_open = open
        def deny(path, *a, **k):                           # noqa: E306
            if str(path).endswith(".err"):
                raise PermissionError(path)
            return real_open(path, *a, **k)
        with mock.patch("builtins.open", deny):
            self.assertIs(self.clip.scan(), True)
        self.clip.write_err(os.path.join(self.tmp, "nowhere", "x.err"), "grund")           # kein Ordner: kein Absturz


class DeepJsonTests(unittest.TestCase):               # D17
    def test_a_deeply_nested_line_is_an_invalid_request_not_a_crash(self):
        for line in (b"[" * 100000, b'{"verb":' + b"[" * 100000, b'{"a":' * 30000):
            out = io.BytesIO()
            ran = []
            h = helper.Helper(run=lambda *a: ran.append(a), sleep=lambda s: None, permissions=lambda: {"updates"})
            helper.serve(io.BytesIO(line + b"\n"), out, h)
            self.assertEqual(json.loads(out.getvalue()), {"r": {"ok": False, "code": "invalid_request"}})
            self.assertEqual(ran, [])


class RerunKeepsEarlierChoicesTests(TmpCase):         # D18
    SERVER = "https://julos.example.org"

    def setUp(self):
        super().setUp()
        self.etc = self.p("etc")
        os.makedirs(self.etc)
        self.unit = self.p("rechner-agent.service")

    def words(self, text):
        with open(os.path.join(self.etc, "permissions"), "w") as f:
            f.write(text)

    def write_unit(self, user="jagent", docker=True, http=True):
        with open(self.unit, "w") as f:
            f.write("[Service]\nUser=%s\n%sExecStart=/usr/bin/python3 /opt/rechner-agent/rechner-agent.py --host%s\n" % (user, "SupplementaryGroups=docker\n" if docker else "", " --allow-http" if http else ""))

    def rerun(self, *args):
        env = dict(os.environ, RECHNER_INSTALL_FAKE_DESKTOP="0", RECHNER_INSTALL_FAKE_ETC=self.etc, RECHNER_INSTALL_FAKE_UNIT_FILE=self.unit)
        with tempfile.TemporaryDirectory() as cwd:
            env["RECHNER_INSTALL_FAKE_HOME"] = os.path.join(cwd, "home")
            pr = subprocess.run(["sh", SCRIPT, "--dry-run", "--host", "--server", self.SERVER, *args], capture_output=True, text=True, cwd=cwd, timeout=60, env=env)
        return pr.returncode, pr.stdout, pr.stderr

    def test_the_words_of_the_permission_file_stay_without_being_named_again(self):
        self.words("# header\nfiles-root\nwol nas aa:bb:cc:dd:ee:ff\nunknownword\n")
        rc, out, err = self.rerun()
        self.assertEqual(rc, 0, err)
        self.assertIn("Actions you allow on this machine (each one still needs your confirmation in the app): files-root wol", out)
        self.assertNotIn("No action words", out)
        self.assertNotIn("unknownword", out)
        self.assertIn("add the words: files-root wol", out)
        rc, out, err = self.rerun("--allow", "logs")                                            # ... und was dieser Lauf nennt, kommt dazu
        actions = [l for l in out.splitlines() if l.startswith("Actions you allow")][0]
        self.assertEqual(sorted(actions.split(": ")[-1].split()), ["files-root", "logs", "wol"])

    def test_an_empty_or_missing_file_means_no_word_as_before(self):
        rc, out, err = self.rerun()
        self.assertIn("No action words", out)
        self.words("# nothing\n")
        rc, out, err = self.rerun()
        self.assertIn("No action words", out)

    def test_a_word_that_is_held_by_a_wol_line_is_not_appended_again(self):
        self.assertIn('([[:space:]#].*)?', SCRIPT_TEXT)
        rc, out, _ = sh('grep -Eq "^[[:space:]]*wol([[:space:]#].*)?\\$" "%s" && echo held' % self.put("p", "wol nas aa:bb:cc:dd:ee:ff\n"))
        self.assertIn("held", out)
        rc, out, _ = sh('grep -Eq "^[[:space:]]*wol([[:space:]#].*)?\\$" "%s" || echo free' % self.put("q", "wol-any\n"))
        self.assertIn("free", out)

    def test_the_helper_unit_keeps_the_real_file_system_for_files_root_from_an_earlier_run(self):
        unit = HelperUnitTests.unit
        self.assertNotIn("ProtectHome=yes", unit(self, "files-root"))
        self.assertIn("ProtectHome=yes", unit(self, "updates"))

    def test_the_service_account_comes_from_the_installed_unit_unless_named(self):
        self.write_unit(user="jagent")
        rc, out, err = self.rerun()
        self.assertEqual(rc, 0, err)
        self.assertIn("service account jagent", out)
        rc, out, err = self.rerun("--user", "other")
        self.assertIn("service account other", out)                                              # was man nennt, gilt
        for bad in ("root", "-x", "a b"):
            self.write_unit(user=bad)
            rc, out, err = self.rerun()
            self.assertIn("service account rechner-agent", out, bad)                              # ein unbrauchbarer Name faellt auf den Standard zurueck
        os.unlink(self.unit)
        self.assertIn("service account rechner-agent", self.rerun()[1])

    def test_the_docker_group_and_allow_http_of_the_installed_unit_stay(self):
        self.words("docker\n")
        rc, out, err = self.rerun()
        self.assertIn("docker is allowed, but the agent has no access to the Docker socket", err)           # ohne Unit: die Warnung wie bisher
        self.write_unit(docker=True, http=False)
        rc, out, err = self.rerun()
        self.assertNotIn("no access to the Docker socket", err)
        body = SCRIPT_TEXT
        unit_text = shell_function("unit_text")
        for docker, http, want_docker, want_http in ((0, 0, False, False), (1, 0, True, False), (0, 1, False, True)):
            rc, out, e = sh('RUN_USER=u RUN_GROUP=g PYTHON=/usr/bin/python3 APP_DIR=/opt/x RUN_HOME=/var/lib/u\nDOCKER_GROUP=%d ALLOW_HTTP=0 UNIT_HTTP=%d\n' % (docker, http) + unit_text + "\nunit_text")
            self.assertEqual("SupplementaryGroups=docker" in out, want_docker)
            self.assertEqual(" --allow-http" in out, want_http)
        self.assertIn('[ "$UNIT_DOCKER" = 1 ]', body)

    def test_the_installed_http_flag_never_opens_the_server_address_check(self):
        self.write_unit(docker=False, http=True)
        env_server = "http://example.org"
        env = dict(os.environ, RECHNER_INSTALL_FAKE_DESKTOP="0", RECHNER_INSTALL_FAKE_ETC=self.etc, RECHNER_INSTALL_FAKE_UNIT_FILE=self.unit)
        with tempfile.TemporaryDirectory() as cwd:
            pr = subprocess.run(["sh", SCRIPT, "--dry-run", "--host", "--server", env_server], capture_output=True, text=True, cwd=cwd, timeout=60, env=env)
        self.assertNotEqual(pr.returncode, 0)
        self.assertIn("without TLS", pr.stderr)


if __name__ == "__main__":
    unittest.main()
