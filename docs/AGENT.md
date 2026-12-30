# The Rechner agent

Source: `agent/`. It began as the JulOS agent (agent 0.13.0, copied from JulOS `next/src/JulOS/AgentFiles`, branch `dev`) and became the Rechner agent with 0.14.0; 0.15.0 adds process actions; 0.16.0 adds the network cards (`nics`) and Wake-on-LAN; 0.17.0 closes the last gaps of the security review (see "Security fixes"); 0.18.0 (current) takes over what the JulOS agent gained since the copy (two roles per machine, `--code-stdin`, app-set wake targets).
Decision and the steps A1 to A5: [DESIGN.md](DESIGN.md), "The Rechner agent".

## What it does
Up to two agents per machine (see "Two agents on a desktop machine"), each with its own enrolment and one outbound WebSocket link (`/api/agent-link`), with two groups of abilities:
- **Host abilities** (every mode): `GET /v1/host/sysinfo|updates|services|docker|processes` read only; confirmed actions (updates, reboot, services, containers, logs, SMART, files as root, process actions) only with a permission word.
- **Desktop abilities** (a machine with a graphical session): windows, programs, mode, photo, file and clipboard.
- Modes: `--host` (system service `rechner-agent`, own user, standard library only) and `--desktop` (the user's own process in the session, never root).

## Two agents on a desktop machine (0.18.0)
| Role | Runs as | Answers | Root helper |
| --- | --- | --- | --- |
| `host` (`--role host`) | the system service (`rechner-agent`, sandboxed unit) | `/v1/host/*` | only this account reaches its socket |
| `desktop` (`--desktop --role desktop`) | the person's user, in the session | everything else (windows, programs, clipboard, photo, file) | never; `/v1/host/*` answers `403 {"error":"not_permitted","role":"desktop"}` |

Without `--role` the agent behaves as before (one agent for both), so a self-updated old installation keeps working. Exactly one agent answers `/v1/host/*`: the installer gives the session agent `--role desktop` only when a system service with a token runs; otherwise the desktop agent stays the only one, with the permission words and the root helper. The server routes by path and tells the two apart by the `role` in the `hello` and by enrolment.
The installer: a machine with a graphical session and the desktop stack gets both (system service first) when the service can get a token (a code, one it has, or the old agent's), others only the service. Without a token only the desktop agent is set up or updated. `--desktop` / `--host` install only one. Two codes, `--code-host` and `--code-desktop` (`--code` for a run with one agent); each goes to the agent through stdin (`--code-stdin`). An existing single desktop agent is switched to the role `desktop` and keeps its token; the service is added. The permission words belong to the service; `--user` names the person of the session agent (with `--host` the service account). Without root only the desktop agent is set up.

The link protocol is unchanged from JulOS (hello, welcome, req/res, put/pull, update; enrolment `POST /api/agent-link/enroll`), so a JulOS server accepts this agent as before. Two names stay on the wire on purpose:
the self-update accepts the path `/agent-files/rechner-agent.py` and, because a JulOS server still names it, `/agent-files/julos-agent.py` (the URL is always built from the agent's own server address; version, SHA-256 and release signature are checked, see [Signed updates](#signed-updates-agent-0190); never a downgrade);
the shared folder `~/julos-uploads` (socket and clipboard exchange with a server on the same machine) keeps its name.

## Signed updates (agent 0.19.0)

An agent installs an update only when the new file carries a signature made on GitHub when the version was released. The server holds no private key, so it cannot make one.

- **Signing:** the release workflow signs every file of `agent/` with `ssh-keygen -Y sign` (OpenSSH signatures, no own cryptography) through `scripts/sign-agent-files.py`, with the private key from the repository secret `AGENT_SIGNING_KEY`.
  The namespace names the file (`julos-agent-update:<file name>`), so the signature of one file is none for another. `FILE.sig` goes into the image beside the file. A build without the secret (a fork, a local `docker build`) has no signatures.
- **Checking:** the agent fetches the file, compares the SHA-256, fetches `<address>.sig` and runs `ssh-keygen -Y verify` (`/usr/bin/ssh-keygen` or `/usr/local/bin/ssh-keygen`, fixed arguments, 20 s limit) against the public keys built into it (`UPDATE_KEYS`).
  The checked bytes are the bytes written. The name (`AGENT_NAME`) and the version inside the file must fit, and the version must be higher than the running one.
- **Refused:** the file is not replaced, the running agent goes on and tells the server one fixed word: `unsigned` (the server has no signature), `bad_signature`, `no_ssh_keygen` (none, or older than OpenSSH 8.1: install `openssh-client`) or `verify_failed`.
- **The first hop:** an agent older than 0.19.0 does not know signatures and takes this one version without one. Every version after it must be signed.
- **The installer** checks the signature of what it downloads when `ssh-keygen` is there, and says so when it cannot (no `ssh-keygen`, or a server without signatures); a signature that does not fit ends it. A first install still trusts your server: the installer itself comes from it.
- **A new key:** release a version whose `UPDATE_KEYS` names the old and the new public key (and the same list in `install-agent.sh`), let every machine take it, then change the secret; a later version drops the old key.

The rechner image carries the agent files and their signatures in `/app/agent-files`; the app does not serve them. A JulOS server that serves this agent has to sign it the same way (file name `rechner-agent.py`).

## Permission words
`/etc/rechner-agent/permissions`, owned by root, one word per line, empty by default (the agent can only read). The agent cannot change it. Words: `updates reboot services docker logs disks files-root processes wol wol-any`.
`wol` also stands for lines `wol NAME aa:bb:cc:dd:ee:ff [BROADCAST]` (the targets, see Wake-on-LAN below); a file that holds such a line has the word.
`files-root` is root: the Files app may then read and write any file as root (`/etc/shadow`, cron, unit files, ssh keys), so whoever can use it can reach everything root can. The helper keeps the agent's own files (`/etc/rechner-agent`, `/usr/local/libexec/rechner-agent`, `/opt/rechner-agent`, `/var/lib/rechner-agent`) and every folder above them (`/etc`, `/opt`, `/usr/local`, `/var/lib`, `/`) from being renamed or deleted through the Files app, but that is a guard rail, not a limit. Allow the word only where you accept that.
The helper runs with `/usr/bin/python3 -I` and answers only the user id of the agent's account (`--agent-uid N` in its unit, checked on the socket with `SO_PEERCRED`; a unit without it answers nobody, and a connection whose `SO_PEERCRED` cannot be read is refused too), on top of the socket's own rights. For the agent a refusal of the helper (`peer_refused`) is the same as no helper: `503 helper_unavailable`.
The permissions file is opened once, never through a symbolic link, and the owner and mode of the opened file are checked.
The word `services` never reaches the agent's own units (`rechner-agent*`, for any operation including `start`; the agent refuses it with `protected_unit` before it asks the helper, and the helper refuses it again) and does not stand for power: `systemd-reboot`, `-poweroff`, `-halt`, `-kexec` and `-soft-reboot`, and the sleep units `systemd-suspend`, `-hibernate`, `-hybrid-sleep` and `-suspend-then-hibernate`, need the word `reboot` (sleep is power).
The root helper (`/usr/local/libexec/rechner-agent/rechner-agent-helper.py`, socket `/run/rechner-agent-helper.sock`) is installed only when a word that needs root is set, and re-reads the file at every request.
The installer only adds words (`--allow a,b`); it never removes one. A re-run reads back what an earlier run set (the words of the file, the service account, the Docker group and `--allow-http` of the unit) and keeps it, so a re-run to update the helper never undoes a choice; it only ever adds (to take a word away, edit the file as root). Updates sent through the link replace only `rechner-agent.py` and never switch a word on. An update sent through the link is refused with `409 busy` while a write action runs (so the restart cannot cut it off); the server asks again later. An action cannot start while the update replaces the file and restarts.
The agent itself no longer has the options `--allow-updates` and `--allow-reboot`; it takes rights only from `/etc/rechner-agent/permissions`, which the installer writes (`install-agent.sh --allow updates,reboot`; the installer's own `--allow-updates` stays).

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

A request body on the local socket over 8192 bytes is answered with 413, an unreadable or negative length with 400.

## Migration from julos-agent
Run `install-agent.sh` on a machine that has the JulOS agent (one agent or two); no new code is needed for an agent that is there.
- Order: nothing old is stopped or removed until the new system service is enrolled and runs (files, token, words, helper download and enrolment come first). After a failure the old agent keeps running and enabled; run the installer again. A single old desktop agent that has words or a root helper is left untouched until there is a service. An old `julos-agent` of a desktop is only stopped and switched off when the new agent really runs; from a terminal without a display (sudo over SSH) it stays as it is, running and enabled, and the next run in the desktop session moves it. The exception: when the system service runs and the old desktop agent still answers the host requests itself, its process is ended at once (that user's process of that file only), and the window bar is back at the next login. Its app-set wake targets move with it. Without systemd the move cannot be checked and the old agent stays.
- Roles: an old system service becomes the system service, an old session agent the session agent; both tokens move. A JulOS machine with a single desktop agent gets the service added (it needs a code of its own).
- Wake targets: well-formed `wol NAME MAC [BROADCAST]` lines of the old permissions file move to the new one; `wol-targets.json` (targets an app set) moves to the service's state folder, mode 0600, written as its user.
- A second run moves nothing: words are read from the old file only while there is no new permissions file and no `.moved-to-rechner` mark beside the old one (root writes it once the old agent is gone, so a word the owner removed stays removed, also after uninstall and install), and an existing token or target file is kept.
- The old root helper goes once the service runs and no single old desktop agent is left that uses it.
- Token: copied from the old config (`/var/lib/julos-agent/.config/julos/agent.json`, or `~/.config/julos/agent.json` of the desktop user) to the new place, mode 0600. Only a regular file (no link, no link in its path) that the old account owns is taken; it is written as the agent's user, so root never creates or follows anything in the new place. If a new token exists already it is kept. The server sees the same agent.
- Words: read from `/etc/julos-agent/permissions` and added to the new file. Only if root owns the file and its folder and nobody else can write them; otherwise nothing is carried over (a refusal, never a widening). Unknown words are dropped. `--allow` words are added on top.
- Docker access: an old unit with `SupplementaryGroups=docker` makes the new one get it too (the same state as before).
- Old service: `julos-agent.service` and `julos-agent-helper.socket` are stopped and disabled, their unit files and the old helper folder removed; on a desktop the old agent is stopped, `julos-agent.desktop`, `julos-clip.desktop` and a user unit are removed.
- Left behind (listed at the end): `/etc/julos-agent`, `/opt/julos-agent`, `/var/lib/julos-agent`, the user `julos-agent`; on a desktop `~/.local/share/julos` and `~/.config/julos`. Delete them when you are happy.
- `--dry-run` shows every step. Not covered by tests: the real run (needs root and systemd).

## Security fixes of the root side (agent 0.16.x)
The installer writes and installs in the user's folder only as that user (a planted link is replaced, never followed by root), refuses root as `--user`, changes the owner of `/var/lib/NAME` and removes it only for an account it created itself, runs the helper as `/usr/bin/python3 -I --agent-uid N`, adds a newline before a new permission word and checks the size of a wget download. The root helper checks the process verb through a pidfd, refuses the agent's own units and the power units without the word `reboot`, reads program output with a deadline, drops a client that stops reading, checks that an opened folder is the checked one, never keeps setuid or setgid on a replaced file, reads only regular files (through `O_PATH`), and never takes a nested request line as a crash. The clipboard helper keeps scanning when an entry vanishes. Tests: `agent/tests/test_root_fixes.py`.
Last points (0.17.0): the installer compares account names as fixed strings (a dotted `--user` matches no other name); a desktop re-run without sudo dies only for words named in this run or carried over from the old agent, while words an earlier run left in the file keep the old path (the permission file and the helper are left as they are, with one note line); the old service account is read from `User=` of the old unit (fallback `julos-agent`). The helper refuses a thread id as `thread` before it opens a pidfd and needs a readable `SO_PEERCRED`. Tests: `agent/tests/test_gate_points.py`.

## Reading what the machine runs (0.14.0)
- `GET /v1/host/processes`: `{processes:[{pid, ppid, name, user, state, cpu, rss, threads, start, nice, cmd}], count, truncated, windowMs}` from `/proc`. `cpu` is percent of one core over a short window of two readings (about 0.4 s); `rss` in bytes; `start` is seconds since the epoch; `cmd` is capped at 200 characters; at most 800 processes (the busiest by CPU, then by memory). Read only: no permission word. Ending or re-prioritising a process is a separate action behind the word `processes`, see below.
- `GET /v1/host/sysinfo` carries `cpuCores` (and `cpuPercent` for all cores): percent per core over the same kind of window.
- `GET /v1/host/sysinfo` carries `nics` (0.16.0): `[{name, mac, up, ipv4:[cidr...], wol?}]`, the real network cards (wired and wireless) from `/sys/class/net`. Left out: `lo`, devices without `/sys/class/net/<n>/device` (bridges, VLANs, tunnels, veth), bridges, and names starting with docker, br-, virbr, tap, tun, veth and the like; a card without a usable address (all zero). `mac` is lower case `aa:bb:..`; `up` is `operstate == up`; `ipv4` comes from the address list the agent already reads (IPv4 only, empty when there is none); `wol` is true or false from `device/power/wakeup` (enabled, disabled) when that file is readable without root, otherwise the field is missing (the real Wake-on-LAN mode needs `ethtool` as root and is not read). Read only: no word.

## Process actions (0.15.0, word `processes`)
Behind the word `processes` (never on by default; the installer only adds it with `--allow processes`, and installs the root helper for it). Three confirmed actions, each a job like the others (`POST` with a `job` id; one write action at a time; the result is kept in `GET /v1/host/jobs`):
| Path | Body | What happens |
| --- | --- | --- |
| `POST /v1/host/process/end` | `{pid, start}` | SIGTERM (ask the process to end) |
| `POST /v1/host/process/kill` | `{pid, start}` | SIGKILL (force-end) |
| `POST /v1/host/process/renice` | `{pid, nice, start}` | nice value `0..19` for the process and all its threads (only less important than normal, never more) |

`start` (required) is the `start` of the process as `GET /v1/host/processes` showed it (seconds since the epoch). The root helper requires it (the agent must always send it): when the process now has another start time (more than 2 s apart), the pid belongs to a new process and nothing happens. The helper opens a pidfd first, checks the process through `/proc`, and sends the signal through that pidfd (`pidfd_send_signal`), so a pid that was reused meanwhile is never hit; without pidfd support (Python before 3.9, kernel before 5.3) it refuses with `no_pidfd`. So process actions need Python 3.9+ and kernel 5.3+ (pidfd); on an older machine every one of them answers `no_pidfd` and nothing is done. The installer refuses Python before 3.9 (raised from 3.8; the agent itself still starts on 3.8, only these actions need more).
Answers: `200 {ok, pid}`; `404 {error:"gone"}` (no such process any more); `409 {error:"refused", reason}`; `400 invalid_request` with `field` (`pid` not a whole number, `nice` outside `0..19`, `start` missing or not a number); `403 not_permitted` (word missing); `503 helper_unavailable`.
Guards (the agent checks the form and itself, the root helper checks everything again, because it runs as root). Refused with `reason`:
- `pid`: pid 1 or lower, or above the kernel's maximum;
- `protected`: the helper, the agent on this connection (socket peer) and all their parents;
- `kernel_thread`: no `/proc/<pid>/exe`, or the parent is pid 2;
- `thread`: the number is a thread id (its `Tgid` is another process); this is checked before the pidfd is opened and again after it;
- `zombie`: the process has ended and is only not collected yet;
- `nice`: outside `0..19`, or below the nice value the process has now (renice never makes a process more important; a thread that is less important already keeps its value);
- `no_pidfd`: the machine cannot hold a process by a pidfd, so nothing is done;
- `start_changed`: see above;
- `denied`: the kernel said no.

## Wake-on-LAN (0.16.0, words `wol` and `wol-any`)
`POST /v1/host/wol` sends one Wake-on-LAN packet (magic packet: 6 times `0xFF`, then the hardware address 16 times, UDP port 9) into the network of this machine, so the Rechner app can wake a sleeping PC through another machine that is on. The shape equals JulOS 0.14.1 (`wol_send`), plus the form with `mac`. It needs no root helper and is no job (no `job` id, no entry in `GET /v1/host/jobs`). Never on by default; the installer only adds the words with `--allow wol` / `--allow wol-any`. A machine with the word, or with a target an app set, reports the capability `wol` in the hello.
The word `wol` is granted only by the bare line `wol` or by a line `wol NAME MAC [BROADCAST]` that is well formed; a broken line grants nothing.
The owner's targets live in the root-owned permissions file, as lines `wol NAME aa:bb:cc:dd:ee:ff [BROADCAST]` (NAME lower case, at most 32 characters; at most 4 targets; BROADCAST an IPv4 address, default `255.255.255.255`; a bad line is ignored with a warning; the first of a name counts). The caller chooses, it never gives an address:
| Body | What happens |
| --- | --- |
| `{}` | the first target of the file |
| `{"target":"NAME"}` | that target, sent to its BROADCAST from the file |
| `{"mac":"aa:bb:cc:dd:ee:ff"}` | the same as naming the target whose hardware address this is |
| `{"mac":"..."}` of any other address | only with the second word `wol-any`: sent to the broadcast address of each own network (every up, real network card, each IPv4 address up to /30) and to `255.255.255.255`, from that card's address; `target` is `null` |

Answers: `200 {sent:true, target, mac}` (the form for an unknown address adds `to:[{iface, to}]`); `400 invalid_request` (not an object, a key other than `target` or `mac`, both together, a wrong type; a `broadcast` field is refused on purpose); `400 bad_mac` (not six hex pairs with colons, all zero, or a group or broadcast address such as `ff:ff:..`); `403 not_permitted` with `need:"wol"` (word missing) or `need:"wol-any"` (an unknown address without that word); `403 unknown_target`; `429 rate_limited` (5 s per target, or per address); `500 failed` (nothing could be sent).
A target line without its own `BROADCAST` (or with `255.255.255.255`) is sent through each own network (the broadcast address of every network that is up, with that card's address as sender), like `wol-any`. On a machine whose network card is a bridge member (Proxmox: `vmbr0` holds the address), the addresses of the bridge count as the network of that card. The form with `mac` for a hardware address that is not a target in the permissions file (needs `wol-any`) is limited to one packet burst every 5 seconds for all such addresses together (not per address); targets named in the file keep their own 5-second wait.
### Targets an app sets (0.18.0, JulOS decision 137)
An app with the hub right `agent` can set targets through the agent door, so nobody edits the permissions file after the installation. Role `host` only; no word is needed, and none is given. They live in `wol-targets.json` in the agent's state folder (mode 0600, read at every request; a broken file counts as empty).
| Request | Answer |
| --- | --- |
| `PUT /v1/host/wol/targets/<name>` `{"mac":..,"broadcast":..}` (`broadcast` optional, `255.255.255.255`) | `200 {saved, target, mac}`; `400 invalid_request` (name, MAC, a broadcast that is neither private nor `255.255.255.255`, another field); `409 fixed_target`; `409 too_many_targets` |
| `DELETE /v1/host/wol/targets/<name>` | `200 {removed: true or false}`; `409 fixed_target` |
| `GET /v1/host/wol/targets` | `200 {targets:[{name, mac, broadcast, source: "file" or "app"}]}` |

A name in the root-owned file always wins; file and app targets are at most 4 together. An app target only ever lets the agent send a wake packet to it: it never unlocks `wol-any`. App targets share a limit of 4 sends in 5 s whatever their names (deleting and setting again does not get around it). The link takes `PUT` and `DELETE` only for these paths. A private address that is not a broadcast address is accepted (the contract says private).

Why this way: the permission file is the owner's list of what may be woken, so a stolen link or a bad app cannot make the machine send packets for anyone. `wol-any` is a separate word because it widens the list to every address; even then the destination is only ever a broadcast address of this machine's own networks (never a unicast address, never the internet), and the caller can name no address at all. Tests send no real packet (socket and `/sys` are replaced).
