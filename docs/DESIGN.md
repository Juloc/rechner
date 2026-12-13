# Rechner: design (V1)

Rechner shows how the person's machines are doing: load, processes, services and system updates. Docker apps stay in the Docker app.
The owner's decisions for the look are in the project file `design/rechner-v2/entscheidungen.md` (10 Dec 2026, 9 points); the agreed mockup is `design/rechner-v2/entwurf/` with pictures in `design/bilder/rechner-v2/`. Build with the base's components; a missing part is a stopgap in `Components/` marked `// stopgap: belongs in base (CODE-07)`.

## Scope of V1
- Read only (the owner, 8 Dec: "erst Ansehen, Aktionen danach"), except the first actions of slice 5 (restart and shut down a machine, start/stop/restart a service, through the agent, with history). The other action icons and menus (processes, updates, logs) are drawn (C3) but lead to a page that says the action comes in V1.1; nothing is executed.
- Pages (menu order): Übersicht, Leistung, Prozesse, Dienste, Updates; Settings at the foot.
- Machine bar on every page (like the Docker app): machine switch, system and kernel, cores, memory, free disk, uptime, Live, and the two icons restart and shut down (slice 5: they lead to the question page).

## Where the data comes from
- `Integrations/IHostSource`: one interface for the list of machines and what each reports (sysinfo, per-core CPU, disks, network, temperatures, processes, services, updates).
- `Integrations/FakeHosts`: made-up data for four machines (Heimserver, Cubi, Proxmox, Windows-PC aus), the same numbers as the mockup, moving a little each tick. Used in development, tests, walkthrough and until the JulOS link exists.
- `Integrations/JulosHosts` (slice 3): the hosts door (`GET /api/hosts/v1`, scope `hosts`) and the agent door (`POST /api/agent/v1/hosts/{id}/request`, scope `agent`), both through the base's hub connection (`BaseAppOptions.HubScopes`, decision 416). See JulOS `next/docs/HOSTS-DOOR.md` and `AGENT-DOOR.md`.
- Agent paths used: `/v1/host/sysinfo`, `/v1/host/updates`, `/v1/host/services`, `/v1/host/units` exist today. Processes and per-core values need new agent paths (decision of the owner pending).

## History of the curves
- `Workers/Sampler`: every 5 s while someone looks, every 60 s otherwise, reads each online machine and keeps the live minute in memory.
- Table `samples` (migration): one row per machine and minute (CPU, memory, disk read/write, net in/out, temperature); rows older than 24 h are folded into 5-minute rows, kept 7 days. Ranges: Live 60 s (memory), 1 h, 24 h, 7 days.

## Slices
1. Pages with FakeHosts (this file's pages, read only), texts de/en, walkthrough seed, page budgets. Remove the start app's example feature.
2. Sampler and history table, the range switch on Leistung.
3. JulOS link: hub scopes, JulosHosts, error states (no agent, offline, not permitted). Done (10 Dec), see STATE.md.
4. Agent paths for processes and per-core values (in the JulOS agent, after the owner's yes).
5. V1.1 actions: end/force/priority, service start/stop/restart, updates with a copy first, restart/shut down; each with the confirmation and history. **Built first (branch `v11-actions`): restart/shut down a machine and start/stop/restart a service** (see "Actions" below); end/force/priority, updates with a copy and logs are still to do.

## Actions (slice 5, first part)
- Permission `rechner.act` (administrator only, like `rechner.read`); migration `002_actions.sql`: table `actions` (owner, machine id and name, kind, target, started, result), the last 200 lines per person (`Logic/ActionLog`).
- `IHostSource.Power` and `ControlService`: `JulosHosts` posts through the agent door to `/v1/host/reboot`, `/v1/host/poweroff`, `/v1/host/service/start|stop|restart` with a fresh job number (and the unit for a service), per person like every reading; `FakeHosts` records what it was asked and says ok. The agent's answer becomes a `HostProblem` word (403: `NotPermitted`, unknown path: `TooOld`, a machine with no agent or off: `NoAgent`, `Offline`, anything else: `Unreadable`).
- Pages: the machine bar's icons, the overview's row icons and the services' row icons lead (GET) to `/aktion/{what}?host=..[&unit=..][&from=..]` (`Pages/Hosts/ActionPage`), which asks with the base's `ConfirmDialog`; its button carries the purpose `rechner.act` and so is the confirmation (decision 466), the post calls `Service/Hosts/RunAction` and goes back with a result line. Nothing runs by a link or a visit.
- History "Verlauf": a card at the foot of the overview with the last ten lines of the person (`ReadActions`).

## The Rechner agent (owner's decisions, 10 Dec)
The JulOS agent becomes the Rechner agent: one agent per machine, host and desktop part as today.
- Code lives in this repository (`agent/`): `rechner-agent.py`, the root helper, the installers. JulOS stops shipping agent files.
- With JulOS: apps (Rechner, Files, Remote, Docker) ask JulOS's agent door; JulOS keeps the link, the host list and forwards blindly.
- Without JulOS: the agent may connect to the Rechner app instead (same link protocol, second counterpart). Files and Remote then work without the agent.
- The Rechner app installs and updates the agent (install over SSH with the command put on the terminal line, sudo typed by the person; update = new file sent through the link, checked by its sha256 before it replaces itself; never switches a permission word on).
- Host packages, kernel and the agent's own update belong to the Rechner app; docker-app keeps only Docker and the apps.

### Move in steps
A1. Copy the agent from JulOS `next/src/JulOS/AgentFiles` into `agent/`, rename (paths `/etc/rechner-agent`, the installer carries over token and words from `/etc/julos-agent`); behaviour unchanged, its tests along.
A2. New read paths: `/v1/host/processes` (list and tree), per-core values; process actions behind a new word `processes` (V1.1).
A3. Install and update from the Rechner app (enrolment code asked of JulOS through the hosts door when JulOS is there, else made by the app).
A4. Link server in the Rechner app for the case without JulOS (port of JulOS `Integrations/Agents/AgentLink*`), enrolment codes in its own table.
A5. JulOS (new) drops AgentFiles, AgentUpdater and its install page; keeps link, host list, forwarding. Needs the JulOS thread; only with the owner's yes for the live switch.
