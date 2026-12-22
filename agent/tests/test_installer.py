"""Tests fuer tools/install-agent.sh (der EINE Installer: Desktop und Host) im Trockenlauf: ohne Root, ohne Netz, ohne etwas zu veraendern (siehe docs/AGENT.md).

Der echte Lauf (Benutzer anlegen, Dienst installieren) steht im Handtest im Wegwerf-Container, nicht hier: ein Test darf die Maschine nicht veraendern.
Die Erkennung (Desktop oder Host) wird ueber RECHNER_INSTALL_FAKE_DESKTOP=1|0 (Unterbau und Sitzung), RECHNER_INSTALL_FAKE_HOME und RECHNER_INSTALL_FAKE_HOST gesteuert, die der Installer nur
im Trockenlauf beachtet; so haengt kein Test davon ab, was auf dem Entwicklungsrechner installiert ist.
"""
import hashlib
import http.server
import os
import pwd
import shutil
import subprocess
import tempfile
import threading
import unittest

from test_root_fixes import sh, shell_function

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
TOOLS = ROOT
SCRIPT = os.path.join(TOOLS, "install-agent.sh")
CODE = "ABCDE-FGHIJ"
DESKTOP_CODE = "KLMNO-PQRST"
BOTH = ("--code-host", CODE, "--code-desktop", DESKTOP_CODE)          # a desktop machine gets two agents, so one code each
SERVER = "https://julos.example.org"


def run(*args, env=None, script=SCRIPT, extra_env=None):
    """Der Installer im Trockenlauf (der Aufrufer gibt --dry-run mit). Ohne Angabe ist die Erkennung auf 'kein Desktop' gestellt, damit die Host-Tests unabhaengig vom Rechner sind."""
    with tempfile.TemporaryDirectory() as cwd:
        e = dict(env or os.environ)
        e.setdefault("RECHNER_INSTALL_FAKE_DESKTOP", "0")
        e["RECHNER_INSTALL_FAKE_HOME"] = os.path.join(cwd, "home")
        e.update(extra_env or {})
        p = subprocess.run(["sh", script, *args], capture_output=True, text=True, cwd=cwd, timeout=60, env=e)
        return p.returncode, p.stdout, p.stderr


class DryRunTests(unittest.TestCase):          # der Host-Zweig (--host): unveraendert gegenueber dem frueheren install-host-agent.sh
    def test_a_dry_run_lists_every_step_and_the_unit_and_needs_no_root(self):
        rc, out, err = run("--dry-run", "--host", "--server", SERVER, "--code", CODE)
        self.assertEqual(rc, 0, err)
        for step in ("create the system user rechner-agent", "/opt/rechner-agent", "/var/lib/rechner-agent", "SHA-256", "/etc/rechner-agent/permissions", "enrol this machine", "Dry run finished"):
            self.assertIn(step, out)
        self.assertIn(SERVER + "/agent-files/rechner-agent.py", out)
        self.assertIn(SERVER + "/agent-files/SHA256SUMS", out)
        self.assertNotIn(CODE, out + err)                      # der Code steht nirgends in der Ausgabe

    def test_the_unit_is_locked_down_and_starts_the_agent_in_host_mode(self):
        rc, out, _ = run("--dry-run", "--host", "--server", SERVER, "--code", CODE)
        if "rechner-agent.service:" not in out:
            self.skipTest("no systemd on this machine: the unit is not shown")
        for line in ("User=rechner-agent", "NoNewPrivileges=yes", "ProtectSystem=strict", "ProtectHome=read-only", "PrivateTmp=yes", "CapabilityBoundingSet=", "Restart=on-failure",
                     "ReadWritePaths=/var/lib/rechner-agent /opt/rechner-agent", "--role host"):
            self.assertIn(line, out)
        self.assertNotIn("SupplementaryGroups", out)             # kein docker-Zugriff ohne ausdrueckliche Wahl
        self.assertNotIn("--allow-http", out)

    def test_options_show_up(self):
        rc, out, _ = run("--dry-run", "--host", "--server", SERVER, "--code", CODE, "--allow-updates", "--docker-group", "--user", "jagent")
        self.assertEqual(rc, 0)
        self.assertIn("add the words: updates", out)
        self.assertIn("jagent", out)
        if "rechner-agent.service:" in out:
            self.assertIn("SupplementaryGroups=docker", out)

    def test_no_action_word_is_ever_a_default(self):
        rc, out, err = run("--dry-run", "--host", "--server", SERVER, "--code", CODE)
        self.assertEqual(rc, 0, err)
        self.assertIn("with no word: the agent can only read", out)
        self.assertIn("No action words", out)
        self.assertNotIn("add the words", out)
        self.assertNotIn("rechner-agent-helper", out)              # ohne Wort kein root-Helfer

    def test_allowed_words_install_the_root_helper_only_when_something_needs_root(self):
        rc, out, err = run("--dry-run", "--host", "--server", SERVER, "--code", CODE, "--allow", "updates,logs", "--allow", "logs")
        self.assertEqual(rc, 0, err)
        self.assertIn("add the words: updates logs", out)         # jedes Wort einmal
        if "rechner-agent.service:" in out:                         # nur mit systemd
            self.assertIn(SERVER + "/agent-files/rechner-agent-helper.py", out)
            for line in ("ListenStream=/run/rechner-agent-helper.sock", "SocketUser=root", "SocketGroup=rechner-agent", "SocketMode=0660", "Accept=yes", "StandardInput=socket", "root-owned"):
                self.assertIn(line, out)
            self.assertNotIn("SocketMode=0666", out)
        rc, out, err = run("--dry-run", "--host", "--server", SERVER, "--code", CODE, "--allow", "docker")
        self.assertEqual(rc, 0, err)
        self.assertIn("add the words: docker", out)
        self.assertNotIn("rechner-agent-helper", out)               # Docker geht ueber den Socket, nicht ueber root
        self.assertIn("no access to the Docker socket", err)      # und der Installer sagt, was noch fehlt

    def test_files_root_is_a_known_word_that_needs_the_helper_and_opens_its_sandbox(self):
        rc, out, err = run("--dry-run", "--host", "--server", SERVER, "--code", CODE, "--allow", "files-root")
        self.assertEqual(rc, 0, err)
        self.assertIn("add the words: files-root", out)
        if "rechner-agent.service:" in out:                         # nur mit systemd
            self.assertIn(SERVER + "/agent-files/rechner-agent-helper.py", out)       # das Wort braucht den root-Helfer
            # Mit dem Wort sieht der Helfer das echte Dateisystem (sonst waere /home leer und /tmp ein anderes); die anderen Grenzen bleiben
            self.assertNotIn("ProtectHome=yes", out)
            self.assertNotIn("PrivateTmp=yes\nProtectKernelModules", out)
            self.assertIn("ProtectKernelModules=yes", out)
            self.assertIn("SocketMode=0660", out)
        rc, out, err = run("--dry-run", "--host", "--server", SERVER, "--code", CODE, "--allow", "updates")
        if "rechner-agent.service:" in out:
            self.assertIn("ProtectHome=yes", out)                  # ohne das Wort bleibt die engere Sicht
        rc, out, _ = run("--help")
        self.assertIn("files-root", out)

    def test_unknown_words_are_refused_before_anything_happens(self):
        for bad in ("shell", "updates,root", "updates;id", "UPDATES", "--user"):
            rc, out, err = run("--dry-run", "--host", "--server", SERVER, "--code", CODE, "--allow", bad)
            self.assertNotEqual(rc, 0, bad)
            self.assertNotIn("[would]", out)
        self.assertNotEqual(run("--dry-run", "--host", "--server", SERVER, "--allow")[0], 0)

    def test_uninstall_dry_run_changes_nothing_and_reminds_to_remove_the_agent_in_the_app(self):
        rc, out, _ = run("--dry-run", "--host", "--uninstall")
        self.assertEqual(rc, 0)
        self.assertIn("Agent entfernen", out)
        self.assertNotIn("[do]", out)

    def test_the_server_address_and_the_code_are_checked_before_anything_happens(self):
        bad = [
            (("--server", "http://julos.example.org", "--code", CODE), "without TLS"),
            (("--server", "ftp://julos.example.org", "--code", CODE), "https://"),
            (("--server", "https://user:pw@julos.example.org", "--code", CODE), "do not belong"),
            (("--server", "https://julos.example.org/?x=1", "--code", CODE), "do not belong"),
            (("--server", "https://julos.example.org;rm -rf /", "--code", CODE), "do not belong"),
            (("--server", SERVER, "--code-host", "short"), "--code"),
            (("--server", SERVER, "--code", "ABCDE-FGH!J"), "--code"),
            (("--code", CODE), "--server is required"),
            (("--server", SERVER, "--user", "Bad User"), "--user"),
            (("--server", SERVER, "--user", "a;b"), "--user"),
            (("--server", SERVER, "--user", "-x"), "--user"),
            (("--bogus",), "unknown option"),
        ]
        for args, text in bad:
            rc, out, err = run("--dry-run", "--host", *args)
            self.assertNotEqual(rc, 0, args)
            self.assertIn(text, err, args)
            self.assertNotIn("[would]", out, args)

    def test_plain_http_is_only_accepted_for_localhost_or_on_request(self):
        self.assertEqual(run("--dry-run", "--host", "--server", "http://localhost:18191", "--code", CODE)[0], 0)
        self.assertEqual(run("--dry-run", "--host", "--server", "http://127.0.0.1:8080", "--code", CODE)[0], 0)
        self.assertEqual(run("--dry-run", "--host", "--server", "http://julos.example.org", "--code", CODE, "--allow-http")[0], 0)

    @unittest.skipIf(os.geteuid() == 0, "als root laeuft der echte Pfad")
    def test_without_root_a_real_run_is_refused(self):
        rc, _, err = run("--host", "--server", SERVER, "--code", CODE)
        self.assertNotEqual(rc, 0)
        self.assertIn("needs root", err)

    def test_help_lists_the_options(self):
        rc, out, _ = run("--help")
        self.assertEqual(rc, 0)
        for opt in ("--server", "--code", "--user", "--allow-updates", "--dry-run", "--uninstall", "--docker-group", "--desktop", "--host", "--systemd"):
            self.assertIn(opt, out)

    @unittest.skipUnless(shutil.which("shellcheck"), "shellcheck fehlt")
    def test_shellcheck_is_clean(self):
        for name in ("install-agent.sh",):
            p = subprocess.run(["shellcheck", "-S", "warning", "-s", "sh", os.path.join(TOOLS, name)], capture_output=True, text=True)
            self.assertEqual(p.returncode, 0, p.stdout)


DESKTOP = {"RECHNER_INSTALL_FAKE_DESKTOP": "1"}


class DesktopBranchTests(unittest.TestCase):
    """Der Desktop-Zweig: Agent als Benutzerprozess in der Sitzung, kein Root, kein sudo im Agenten."""

    def test_a_desktop_machine_gets_the_system_service_first_and_the_session_agent_with_its_role(self):
        rc, out, err = run("--dry-run", "--server", SERVER, *BOTH, extra_env=DESKTOP)
        self.assertEqual(rc, 0, err)
        self.assertIn("the system service (role host) and the session agent", out)
        self.assertLess(out.index("Rechner system service (role host)"), out.index("Rechner session agent (role desktop)"))
        self.assertIn("rechner-agent.py --desktop --role desktop", out)
        self.assertIn("--role host", out)
        self.assertIn("rechner-clip.py", out)
        self.assertNotIn(CODE, out + err)
        self.assertNotIn(DESKTOP_CODE, out + err)

    def test_without_a_desktop_only_the_system_service_and_the_desktop_code_is_not_used(self):
        rc, out, err = run("--dry-run", "--server", SERVER, *BOTH, extra_env={"RECHNER_INSTALL_FAKE_DESKTOP": "0"})
        self.assertEqual(rc, 0, err)
        self.assertIn("create the system user rechner-agent", out)
        self.assertNotIn("role desktop", out)
        self.assertIn("--code-desktop is not used", out)

    def test_one_plain_code_is_refused_for_two_agents(self):
        rc, out, err = run("--dry-run", "--server", SERVER, "--code", CODE, extra_env=DESKTOP)
        self.assertNotEqual(rc, 0)
        self.assertIn("give --code-host and --code-desktop", err)
        self.assertNotIn("[would]", out)

    def test_the_one_time_code_goes_to_the_enrol_child_through_stdin_never_on_its_command_line(self):
        with open(SCRIPT) as f:
            text = f.read()
        self.assertIn("--code-stdin", text)
        self.assertNotIn('--code "$ROLE_CODE"', text)
        self.assertNotIn('--code "$CODE', text)

    def test_forcing_the_kind_beats_the_detection(self):
        rc, out, _ = run("--dry-run", "--host", "--server", SERVER, extra_env=DESKTOP)
        self.assertEqual(rc, 0)
        self.assertIn("create the system user rechner-agent", out)
        self.assertNotIn("role desktop", out)
        rc, out, _ = run("--dry-run", "--desktop", "--server", SERVER, extra_env={"RECHNER_INSTALL_FAKE_DESKTOP": "0"})
        self.assertEqual(rc, 0)                                          # ohne Unterbau nur eine Warnung im Trockenlauf
        self.assertIn("Rechner desktop agent for", out)
        self.assertNotIn("--role desktop", out)                          # no system service here: it stays the only agent
        self.assertNotIn("create the system user", out)
        rc, _, err = run("--dry-run", "--desktop", "--host", "--server", SERVER)
        self.assertNotEqual(rc, 0)
        self.assertIn("exclude each other", err)

    def test_a_session_agent_beside_a_service_gets_no_account_unit_permissions_or_helper(self):
        rc, out, err = run("--dry-run", "--desktop", "--server", SERVER, "--code", CODE, "--allow", "updates,logs", extra_env={**DESKTOP, "RECHNER_INSTALL_FAKE_HOST": "1"})
        self.assertEqual(rc, 0, err)
        for text in ("create the system user", "ProtectSystem", "User=rechner-agent", "NoNewPrivileges", "SupplementaryGroups", "/opt/rechner-agent", "/permissions", "rechner-agent-helper"):
            self.assertNotIn(text, out, text)
        self.assertIn("--allow is not used", err)
        self.assertIn("--desktop --role desktop", out)
        self.assertIn("/.local/share/rechner", out)
        self.assertIn("autostart", out)

    def test_without_a_service_the_desktop_agent_is_the_only_one_and_takes_the_words(self):
        rc, out, err = run("--dry-run", "--desktop", "--server", SERVER, "--code", CODE, "--allow", "updates", extra_env=DESKTOP)
        self.assertEqual(rc, 0, err)
        self.assertNotIn("--role desktop", out)
        self.assertIn("add the words: updates", out)
        self.assertNotIn("create the system user", out)
        self.assertNotIn("--allow is not used", err)
        if "systemctl daemon-reload" in out:
            self.assertIn("SocketMode=0600", out)

    def test_words_belong_to_the_system_service_and_only_it_can_reach_the_root_helper(self):
        rc, out, err = run("--dry-run", "--server", SERVER, *BOTH, "--allow", "updates,logs", extra_env=DESKTOP)
        self.assertEqual(rc, 0, err)
        self.assertIn("add the words: updates logs", out)
        self.assertEqual(out.count("add the words"), 1)
        if "systemctl daemon-reload" in out:
            for line in ("SocketUser=root", "SocketGroup=rechner-agent", "SocketMode=0660"):
                self.assertIn(line, out)
            self.assertNotIn("SocketMode=0600", out)
        rc, out, _ = run("--dry-run", "--server", SERVER, *BOTH, extra_env=DESKTOP)
        self.assertIn("with no word: the agent can only read", out)
        self.assertNotIn("add the words", out)
        self.assertNotIn("rechner-agent-helper", out)

    def test_the_session_agent_never_gets_the_docker_group(self):
        rc, out, err = run("--dry-run", "--desktop", "--server", SERVER, "--docker-group", "--allow", "docker", extra_env=DESKTOP)
        self.assertEqual(rc, 0, err)
        self.assertNotIn("usermod -aG docker\n", out)
        self.assertNotIn("SupplementaryGroups", out)
        self.assertNotIn("rechner-agent-helper", out)                      # docker braucht keinen root-Helfer

    @unittest.skipUnless(os.path.isdir("/run/systemd/system"), "no systemd here: the installer falls back to the autostart entry")
    def test_the_user_service_is_an_option_and_an_existing_one_stays(self):
        rc, out, _ = run("--dry-run", "--desktop", "--server", SERVER, "--systemd", extra_env=DESKTOP)
        self.assertEqual(rc, 0)
        self.assertIn("systemd user service", out)
        self.assertIn("ExecStart=", out)
        self.assertIn("--desktop", out)
        rc, out, _ = run("--dry-run", "--desktop", "--server", SERVER, extra_env=DESKTOP)
        self.assertIn("rechner-agent.desktop", out)
        self.assertNotIn("ExecStart=", out)

    def test_an_existing_desktop_installation_is_updated_in_place_without_a_new_code(self):
        with tempfile.TemporaryDirectory() as home:
            old = os.path.join(home, "oldplace")
            os.makedirs(old)
            auto = os.path.join(home, ".config", "autostart")
            os.makedirs(auto)
            with open(os.path.join(auto, "rechner-agent.desktop"), "w") as f:
                f.write('[Desktop Entry]\nType=Application\nExec=/usr/bin/python3 "%s/rechner-agent.py"\n' % old)
            env = {"RECHNER_INSTALL_FAKE_HOME": home}
            with tempfile.TemporaryDirectory() as cwd:
                e = dict(os.environ, RECHNER_INSTALL_FAKE_DESKTOP="0", **env)           # selbst ohne erkennbaren Desktop entscheidet der vorhandene Stand
                p = subprocess.run(["sh", SCRIPT, "--dry-run", "--server", SERVER], capture_output=True, text=True, cwd=cwd, env=e, timeout=60)
            self.assertEqual(p.returncode, 0, p.stderr)
            self.assertIn("only the desktop agent is set up or updated", p.stdout)
            self.assertNotIn("--role desktop", p.stdout)
            self.assertIn("files in " + old, p.stdout)                   # dort, wo er schon liegt
            self.assertIn("no code given for the desktop agent and not enrolled yet", p.stdout + p.stderr)

    def test_an_existing_host_agent_gets_the_session_agent_added_and_stays_alone_without_the_stack(self):
        rc, out, _ = run("--dry-run", "--server", SERVER, extra_env={**DESKTOP, "RECHNER_INSTALL_FAKE_HOST": "1"})
        self.assertEqual(rc, 0)
        self.assertIn("the system service (role host) and the session agent", out)
        rc, out, _ = run("--dry-run", "--server", SERVER, extra_env={"RECHNER_INSTALL_FAKE_HOST": "1"})
        self.assertEqual(rc, 0)
        self.assertNotIn("role desktop", out)

    def test_a_server_is_needed_unless_the_files_lie_next_to_the_script(self):
        rc, _, err = run("--dry-run", "--desktop", extra_env=DESKTOP)            # die Dateien liegen im Checkout neben dem Skript: Weg ueber den lokalen Socket
        self.assertEqual(rc, 0, err)
        with tempfile.TemporaryDirectory() as d:
            lone = os.path.join(d, "install-agent.sh")
            shutil.copy(SCRIPT, lone)
            rc, _, err = run("--dry-run", "--desktop", script=lone, extra_env=DESKTOP)
            self.assertNotEqual(rc, 0)
            self.assertIn("--server is required", err)

    def test_the_same_checks_apply(self):
        for args, text in [(("--server", "http://julos.example.org"), "without TLS"), (("--server", SERVER, "--code-host", "short"), "--code"), (("--server", SERVER, "--allow", "shell"), "unknown word")]:
            rc, out, err = run("--dry-run", "--desktop", *args, extra_env=DESKTOP)
            self.assertNotEqual(rc, 0, args)
            self.assertIn(text, err)
            self.assertNotIn("[would]", out)

    def test_uninstall_dry_run_finds_what_is_installed_and_changes_nothing(self):
        rc, out, _ = run("--dry-run", "--uninstall", extra_env={**DESKTOP, "RECHNER_INSTALL_FAKE_HOST": "1"})
        self.assertEqual(rc, 0)
        self.assertIn("Removing the Rechner host agent", out)
        self.assertIn("Agent entfernen", out)
        self.assertNotIn("[do]", out)
        with tempfile.TemporaryDirectory() as home:
            auto = os.path.join(home, ".config", "autostart")
            os.makedirs(auto)
            os.makedirs(os.path.join(home, "x"))
            open(os.path.join(home, "x", "rechner-agent.py"), "w").close()
            with open(os.path.join(auto, "rechner-agent.desktop"), "w") as f:
                f.write('Exec=/usr/bin/python3 "%s/x/rechner-agent.py"\n' % home)
            rc, out, _ = run("--dry-run", "--uninstall", "--desktop", extra_env={"RECHNER_INSTALL_FAKE_HOME": home})
            self.assertEqual(rc, 0)
            self.assertIn("Removing the Rechner desktop agent", out)
            self.assertIn("rechner-agent.py uninstall", out)


class MigrationTests(unittest.TestCase):
    """The earlier installation (julos-agent) moves over: words never fewer, the old service switched off, a hostile permission file not trusted."""

    def legacy(self, text, mode=None):
        d = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, d, True)
        with open(os.path.join(d, "permissions"), "w") as f:
            f.write(text)
        return d

    def test_the_old_words_are_carried_over_and_the_old_service_is_named(self):
        d = self.legacy("# comment\nupdates\nlogs   # why\nfiles-root\nbogus\n")
        rc, out, err = run("--dry-run", "--host", "--server", SERVER, "--code", CODE,
                           extra_env={"RECHNER_INSTALL_FAKE_LEGACY_ETC": d, "RECHNER_INSTALL_FAKE_LEGACY_HOST": "1"})
        self.assertEqual(rc, 0, err)
        self.assertIn("An earlier installation (julos-agent) was found", out)
        self.assertIn("words carried over from", out)
        self.assertIn("add the words: updates logs files-root", out)
        self.assertNotIn("bogus", out)

    def test_the_old_words_and_the_new_ones_add_up(self):
        d = self.legacy("updates\n")
        rc, out, _ = run("--dry-run", "--host", "--server", SERVER, "--code", CODE, "--allow", "reboot",
                         extra_env={"RECHNER_INSTALL_FAKE_LEGACY_ETC": d, "RECHNER_INSTALL_FAKE_LEGACY_HOST": "1"})
        self.assertEqual(rc, 0)
        self.assertIn("add the words: reboot updates", out)

    def test_an_old_host_agent_decides_for_host_without_a_flag(self):
        d = self.legacy("")
        rc, out, _ = run("--dry-run", "--server", SERVER, *BOTH, extra_env={"RECHNER_INSTALL_FAKE_DESKTOP": "0", "RECHNER_INSTALL_FAKE_LEGACY_ETC": d,
                                                                                      "RECHNER_INSTALL_FAKE_LEGACY_HOST": "1"})
        self.assertEqual(rc, 0)
        self.assertIn("An earlier installation (julos-agent) was found", out)
        self.assertNotIn("role desktop", out)

    def test_nothing_old_means_no_migration(self):
        rc, out, _ = run("--dry-run", "--host", "--server", SERVER, "--code", CODE, extra_env={"RECHNER_INSTALL_FAKE_LEGACY_ETC": "/nonexistent-legacy"})
        self.assertEqual(rc, 0)
        self.assertNotIn("earlier installation", out)

    def test_an_old_desktop_agent_is_switched_off(self):
        rc, out, err = run("--dry-run", "--desktop", "--server", SERVER, "--code", CODE,
                           extra_env={"RECHNER_INSTALL_FAKE_DESKTOP": "1", "RECHNER_INSTALL_FAKE_LEGACY_DESK": "1", "DISPLAY": ":0", "SUDO_USER": os.environ.get("USER", "nobody") or "nobody"})
        if rc != 0 and "no user" in err:
            self.skipTest("no user for a desktop agent here")
        self.assertEqual(rc, 0, err)
        self.assertIn("An earlier desktop agent (julos-agent)", out)

    def two_agent_machine(self, moved):
        """A made-up JulOS machine with both agents, before (moved=False) or after (moved=True) the move; only folders, nothing is changed by a dry run."""
        d = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, d, True)

        def put(path, text="x\n"):
            os.makedirs(os.path.dirname(os.path.join(d, path)), exist_ok=True)
            with open(os.path.join(d, path), "w") as f:
                f.write(text)
            return os.path.join(d, path)

        os.makedirs(os.path.join(d, "etc"))
        os.makedirs(os.path.join(d, "home"))
        put("legacy/permissions", "updates\nwol nas 00:00:5E:00:53:01 192.0.2.255 # the NAS\nwol broken xx\n")
        put("var/julos-agent/.config/julos/agent.json", "{}\n")
        put("var/julos-agent/.local/state/julos/wol-targets.json", "{}\n")
        put("home/.config/julos/agent.json", "{}\n")
        unit = os.path.join(d, "julos-agent.service")
        if moved:
            put("etc/permissions", "updates\n")
            put("var/rechner-agent/.config/rechner/agent.json", "{}\n")
            put("var/rechner-agent/.local/state/rechner/wol-targets.json", "{}\n")
            put("home/.config/rechner/agent.json", "{}\n")
            put("home/.config/autostart/rechner-agent.desktop", "Exec=/usr/bin/python3 rechner-agent.py --desktop --role desktop\n")
        else:
            put("julos-agent.service", "[Service]\nUser=julos-agent\n")
            put("home/.config/autostart/julos-agent.desktop", "Exec=/usr/bin/python3 julos-agent.py --desktop --role desktop\n")
        env = {"RECHNER_INSTALL_FAKE_DESKTOP": "1", "RECHNER_INSTALL_FAKE_VARLIB": os.path.join(d, "var"), "RECHNER_INSTALL_FAKE_ETC": os.path.join(d, "etc"),
               "RECHNER_INSTALL_FAKE_LEGACY_ETC": os.path.join(d, "legacy"), "RECHNER_INSTALL_FAKE_LEGACY_UNIT_FILE": unit, "SUDO_USER": "",
               "DISPLAY": ":0"}
        with tempfile.TemporaryDirectory() as cwd:
            e = dict(os.environ, **env)
            e["RECHNER_INSTALL_FAKE_HOME"] = os.path.join(d, "home")
            p = subprocess.run(["sh", SCRIPT, "--dry-run", "--server", SERVER], capture_output=True, text=True, cwd=cwd, env=e, timeout=60)
        self.assertEqual(p.returncode, 0, p.stderr)
        return p.stdout

    def test_a_two_agent_machine_keeps_both_roles_the_words_the_targets_and_both_tokens(self):
        out = self.two_agent_machine(moved=False)
        self.assertIn("the system service (role host) and the session agent", out)
        self.assertIn("--role host", out)
        self.assertIn("--desktop --role desktop", out)
        self.assertIn("add the words: updates wol", out)
        self.assertIn("add the wake targets of the old agent: nas", out)
        self.assertNotIn("broken", out)
        self.assertEqual(out.count("copy the token"), 2)
        self.assertIn("copy the wake targets", out)
        self.assertIn("julos-agent.service", out)

    def test_a_second_run_moves_nothing_and_does_not_bring_a_removed_word_back(self):
        out = self.two_agent_machine(moved=True)
        self.assertIn("the system service (role host) and the session agent", out)
        for text in ("copy the token", "copy the wake targets", "An earlier", "carried over", "add the wake targets", "add the words: updates wol"):
            self.assertNotIn(text, out, text)
        self.assertIn("add the words: updates", out)                     # what the file here already holds stays, nothing more

    def test_the_wake_target_lines_move_once_and_only_well_formed_ones(self):
        d = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, d, True)
        dest = os.path.join(d, "permissions")
        with open(dest, "w") as f:
            f.write("wol\n")
        body = 'LEGACY_WOL="wol nas 00:00:5e:00:53:01 192.0.2.255\nwol pc 00:00:5e:00:53:02"\n' + shell_function("add_wol_lines") + '\nadd_wol_lines "%s"\nadd_wol_lines "%s"' % (dest, dest)
        rc, out, err = sh(body)
        self.assertEqual(rc, 0, err)
        with open(dest) as f:
            self.assertEqual(f.read(), "wol\nwol nas 00:00:5e:00:53:01 192.0.2.255\nwol pc 00:00:5e:00:53:02\n")

    def test_the_old_token_and_wake_targets_move_for_real_once_and_stay(self):
        d = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, d, True)
        me = pwd.getpwuid(os.getuid()).pw_name
        src = os.path.join(d, "julos-agent", ".local", "state", "julos")
        os.makedirs(src)
        with open(os.path.join(src, "wol-targets.json"), "w") as f:
            f.write('{"nas":{}}')
        dest = os.path.join(d, "rechner-agent", ".local", "state", "rechner", "wol-targets.json")
        body = ('PYTHON=%s LEGACY_USER=%s LEGACY_HOME="%s" RUN_HOME="%s" RUN_USER=%s DESK_HOME="" DESK_USER="" MOVED_MARK=/nonexistent-mark\nwarn() { :; }\nact() { shift; "$@"; }\n'
                % (shutil.which("python3"), me, os.path.join(d, "julos-agent"), os.path.join(d, "rechner-agent"), me))
        body += "\n".join(shell_function(n) for n in ("legacy_read", "migrate_token", "migrate_wol_targets")) + "\nmigrate_wol_targets"
        rc, out, err = sh(body)
        self.assertEqual(rc, 0, err)
        self.assertEqual(os.stat(dest).st_mode & 0o777, 0o600)
        with open(dest, "w") as f:
            f.write("{}")                                    # the app removed the targets since
        rc, out, err = sh(body)
        self.assertEqual(rc, 0, err)
        with open(dest) as f:
            self.assertEqual(f.read(), "{}")

    def test_the_installer_never_writes_a_word_the_old_file_did_not_have(self):
        with open(SCRIPT) as f:
            text = f.read()
        self.assertIn('NAMED_WORDS="$ALLOW_WORDS $LEGACY_WORDS"', text)
        self.assertIn('ALLOW_WORDS="$NAMED_WORDS $INSTALLED_WORDS"', text)
        self.assertNotIn("LEGACY_WORDS=\"$KNOWN_WORDS", text)


if __name__ == "__main__":
    unittest.main()
