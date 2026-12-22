# Rechner agent

One small agent per machine. It connects **outwards** to a server (JulOS, or later the Rechner app) and answers a fixed set of requests: system values,
processes, updates, disks, services, Docker, and on a desktop also windows, programs and the clipboard. Nothing listens on the machine.

- `rechner-agent.py`: the agent (Python 3.8+, standard library, the installer needs 3.9+; process actions need Python 3.9+ and kernel 5.3+; a desktop also needs PyGObject, GTK 3 and Wnck).
- `rechner-agent-helper.py`: the small root side of confirmed actions (installed only when a permission word needs root).
- `rechner-clip.py`: the clipboard helper of a desktop.
- `install-agent.sh`: the one installer (a system service, on a desktop machine also a session agent; update, migration from `julos-agent`, `--uninstall`, `--dry-run`).
- `tests/`: Python tests, run with `python3 -I -m unittest discover -s tests -t tests` from this folder.

Reading needs no permission. Every action needs a word in `/etc/rechner-agent/permissions` (root's file, empty by default) and a confirmation in the app.
Details, words, paths and the move from `julos-agent`: [docs/AGENT.md](../docs/AGENT.md).

```sh
curl -fsSL https://os.example.com/agent-files/install-agent.sh -o install-agent.sh
sudo sh install-agent.sh --dry-run --server https://os.example.com --code-host ABCDE-FGHIJ --code-desktop KLMNO-PQRST
```
