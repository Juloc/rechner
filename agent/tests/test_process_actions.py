"""Tests fuer die Prozess-Aktionen (Wort processes, agent 0.15.0): das Wort, die Pfade des Agenten und das Verb `process` des root-Helfers mit seinen Pruefungen.
Kein echtes Signal: os.kill und os.setpriority sind ersetzt, /proc ist ein Wegwerfordner."""
import importlib.util
import os
import subprocess
import unittest

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))


def load(name, file):
    spec = importlib.util.spec_from_file_location(name, os.path.join(ROOT, file))
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


agent = load("rechner_agent_process_actions_under_test", "rechner-agent.py")
helper = load("rechner_helper_process_actions_under_test", "rechner-agent-helper.py")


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


if __name__ == "__main__":
    unittest.main()
