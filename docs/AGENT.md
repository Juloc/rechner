# The Rechner agent

Source: `agent/`. It began as the JulOS agent (agent 0.13.0, copied from JulOS `next/src/JulOS/AgentFiles`, branch `dev`) and became the Rechner agent with 0.14.0; 0.15.0 adds process actions.
Decision and the steps A1 to A5: [DESIGN.md](DESIGN.md), "The Rechner agent".

## What it does
One agent per machine, two groups of abilities in one process, one enrolment, one outbound WebSocket link (`/api/agent-link`):
- **Host abilities** (every mode): `GET /v1/host/sysinfo|updates|services|docker|processes` read only; confirmed actions (updates, reboot, services, containers, logs, SMART, files as root, process actions) only with a permission word.
- **Desktop abilities** (a machine with a graphical session): windows, programs, mode, photo, file and clipboard.
- Modes: `--host` (system service `rechner-agent`, own user, standard library only) and `--desktop` (the user's own process in the session, never root). The installer decides; an existing installation decides first.

The link protocol is unchanged from JulOS (hello, welcome, req/res, put/pull, update; enrolment `POST /api/agent-link/enroll`), so a JulOS server accepts this agent as before. Two names stay on the wire on purpose:
the self-update accepts the path `/agent-files/rechner-agent.py` and, because a JulOS server still names it, `/agent-files/julos-agent.py` (the URL is always built from the agent's own server address; version and SHA-256 are checked; never a downgrade);
the shared folder `~/julos-uploads` (socket and clipboard exchange with a server on the same machine) keeps its name.

## Permission words
`/etc/rechner-agent/permissions`, owned by root, one word per line, empty by default (the agent can only read). The agent cannot change it. Words: `updates reboot services docker logs disks files-root processes`.
The root helper (`/usr/local/libexec/rechner-agent/rechner-agent-helper.py`, socket `/run/rechner-agent-helper.sock`) is installed only when a word that needs root is set, and re-reads the file at every request.
The installer only adds words (`--allow a,b`); it never removes one. Updates sent through the link replace only `rechner-agent.py` and never switch a word on.

## Paths and names
| What | Host | Desktop |
| --- | --- | --- |
| User | system user `rechner-agent` (no login) | the person's own user |
| Files | `/opt/rechner-agent/` | `~/.local/share/rechner/` |
| Token | `/var/lib/rechner-agent/.config/rechner/agent.json` (0600) | `~/.config/rechner/agent.json` (0600) |
| Log, state | `/var/lib/rechner-agent/.local/state/rechner/` | `~/.local/state/rechner/` |
| Service | systemd `rechner-agent.service` | autostart `rechner-agent.desktop` or user unit `rechner-agent.service` |
| Permissions | `/etc/rechner-agent/permissions` | same |
| Environment (tests) | `RECHNER_AGENT_CONFIG`, `_STATE`, `_PERMISSIONS`, `_HELPER_SOCKET`, `_DOCKER_SOCKET`, `_DIR`, `_UNIT`, `_PANEL_STATE` | |

## Migration from julos-agent
Run `install-agent.sh` on a machine that has the JulOS agent; no new code is needed.
- Token: copied from the old config (`/var/lib/julos-agent/.config/julos/agent.json`, or `~/.config/julos/agent.json` of the desktop user) to the new place, mode 0600. If a new token exists already it is kept. The server sees the same agent.
- Words: read from `/etc/julos-agent/permissions` and added to the new file. Only if root owns the file and its folder and nobody else can write them; otherwise nothing is carried over (a refusal, never a widening). Unknown words are dropped. `--allow` words are added on top.
- Docker access: an old unit with `SupplementaryGroups=docker` makes the new one get it too (the same state as before).
- Old service: `julos-agent.service` and `julos-agent-helper.socket` are stopped and disabled, their unit files and the old helper folder removed; on a desktop the old agent is stopped, `julos-agent.desktop`, `julos-clip.desktop` and a user unit are removed.
- Left behind (listed at the end): `/etc/julos-agent`, `/opt/julos-agent`, `/var/lib/julos-agent`, the user `julos-agent`; on a desktop `~/.local/share/julos` and `~/.config/julos`. Delete them when you are happy.
- `--dry-run` shows every step. Not covered by tests: the real run (needs root and systemd).

## Reading what the machine runs (0.14.0)
- `GET /v1/host/processes`: `{processes:[{pid, ppid, name, user, state, cpu, rss, threads, start, nice, cmd}], count, truncated, windowMs}` from `/proc`. `cpu` is percent of one core over a short window of two readings (about 0.4 s); `rss` in bytes; `start` is seconds since the epoch; `cmd` is capped at 200 characters; at most 800 processes (the busiest by CPU, then by memory). Read only: no permission word. Ending or re-prioritising a process is a separate action behind the word `processes`, see below.
- `GET /v1/host/sysinfo` carries `cpuCores` (and `cpuPercent` for all cores): percent per core over the same kind of window.

## Process actions (0.15.0, word `processes`)
Behind the word `processes` (never on by default; the installer only adds it with `--allow processes`, and installs the root helper for it). Three confirmed actions, each a job like the others (`POST` with a `job` id; one write action at a time; the result is kept in `GET /v1/host/jobs`):
| Path | Body | What happens |
| --- | --- | --- |
| `POST /v1/host/process/end` | `{pid, start?}` | SIGTERM (ask the process to end) |
| `POST /v1/host/process/kill` | `{pid, start?}` | SIGKILL (force-end) |
| `POST /v1/host/process/renice` | `{pid, nice, start?}` | nice value `0..19` for the process and all its threads (only less important than normal, never more) |

`start` is the `start` of the process as `GET /v1/host/processes` showed it (seconds since the epoch). When it is given and the process now has another start time (more than 2 s apart), the pid belongs to a new process and nothing happens.
Answers: `200 {ok, pid}`; `404 {error:"gone"}` (no such process any more); `409 {error:"refused", reason}`; `400 invalid_request` (form: `pid` not a whole number, `nice` outside `0..19`, `start` not a number); `403 not_permitted` (word missing); `503 helper_unavailable`.
Guards (the agent checks the form and itself, the root helper checks everything again, because it runs as root). Refused with `reason`:
- `pid`: pid 1 or lower, or above the kernel's maximum;
- `protected`: the helper, the agent on this connection (socket peer) and all their parents;
- `kernel_thread`: no `/proc/<pid>/exe`, or the parent is pid 2;
- `nice`: outside `0..19`;
- `start_changed`: see above;
- `denied`: the kernel said no.
