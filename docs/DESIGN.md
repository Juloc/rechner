# Rechner: design (V1)

Rechner shows how the person's machines are doing: load, processes, services and system updates. Docker apps stay in the Docker app.
The owner's decisions for the look are in the project file `design/rechner-v2/entscheidungen.md` (10 Dec 2026, 9 points); the agreed mockup is `design/rechner-v2/entwurf/` with pictures in `design/bilder/rechner-v2/`. Build with the base's components; a missing part is a stopgap in `Components/` marked `// stopgap: belongs in base (CODE-07)`.

## Scope of V1
- Read only (the owner, 8 Dec: "erst Ansehen, Aktionen danach"). The action icons and menus are drawn (C3) but lead to a page that says the action comes in V1.1; nothing is executed.
- Pages (menu order): Übersicht, Leistung, Prozesse, Dienste, Updates; Settings at the foot.
- Machine bar on every page (like the Docker app): machine switch, system and kernel, cores, memory, free disk, uptime, Live, and the two icons restart and shut down (they come in V1.1).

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
3. JulOS link: hub scopes, JulosHosts, error states (no agent, offline, not permitted).
4. Agent paths for processes and per-core values (in the JulOS agent, after the owner's yes).
5. V1.1 actions: end/force/priority, service start/stop/restart, updates with a copy first, restart/shut down; each with the confirmation and history.
