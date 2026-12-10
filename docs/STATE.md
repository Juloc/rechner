# State

Slices 1 (read only, stand-in machines) and 2 (history of the curves) are built. Handing over:

## Done
- Pages: Übersicht `/`, Leistung `/leistung`, Prozesse `/prozesse` (list/tree, search, filters, sort, side panel, row menu), Dienste `/dienste`, Updates `/updates` (machine as group, "Kopie vorher", selection pill), `/soon/{what}` (every action: "Kommt in V1.1"), Settings.
- Data: `Integrations/IHostSource` with `FakeHosts` (four machines, deterministic per minute). Services are read only (`Service/Hosts/`).
- All pages work without script; the page budgets pass; pure tests in `tests/Rechner.Tests/RulesTests.cs`.

- History (slice 2): `Workers/Sampler` reads each online machine every 5 s while somebody looks at Leistung (`Workers/ViewTracker`, told by `ReadPerformance`, 2 min window), else every 60 s; the minute in progress stays in memory, its mean is written as one row of `samples` (`Migrations/001_samples.sql`). Hourly (and at the start) `SampleLog.Maintain` folds rows older than 24 h into 5-minute rows and deletes rows older than 7 days. Leistung's range switch draws 1 Std. / 24 Std. / 7 Tage on the server from the table (Chart of the base, no script); too few rows says so in a sentence. Rules in `Logic/SampleMath.cs` (pure), tests in `HistoryTests.cs` (pure plus against the table). Why no owner column: `docs/DECISIONS.md`.
- `FakeHosts.SampleAt` is one function of the minute for the tiles, the live curves and the sampler. A 7-day backfill for pictures is the last statement of `scripts/walkthrough-seed.sql` (dev only; also run by hand against a dev database); `scripts/walkthrough-pages.txt` walks four ranges.

## Stopgaps (belong in base, CODE-07)
`Components/MachineBar`, `Tiles` (`StatTiles`, `PerfTiles`, `FactGrid`, `CoreGrid`), `Markup`, plus `Fmt` and `Tags` (formatting helpers) and their CSS in `Assets/app.css`.

## Base gaps
- `Chart` gives two series the base's category colours (blue/yellow), not graphite; there is no graphite pair for stacked series (UI-01 wants colour for states only).
- A worker has no way to run a service (no scope outside a request): `Sampler` uses Logic directly (docs/DECISIONS.md).
- Table tree: only two levels under a root (deeper rows are flattened).
- No app-level machine bar / machine switch; no five-box number strip.
- A small inline-markup component is missing (`Markup` here).
- Update list lead dots in the machine card show the base's default blue, not the graphite accent (not fixed).

## Not verified
- Docker build and `base/tools/check.sh`, the walkthrough run.
- Real machines: "Live" does not stream; values change on reload only. The sampler's real-time loop (5 s / 60 s, `ExecuteAsync`) is not tested, only `TickAsync` and `MaintainAsync`; the last partial minute is lost on a stop.
- The walkthrough with the new seed statement (Docker) was not run; it was applied to the dev database by hand.
- The two disk tiles share one history (machine total); a gap (machine off) is not drawn as a gap, the places just follow each other.
- The right-click menu is wired but not tested with script in a browser.
- Page-wide counts come from the 15 sample processes.

## The agent (A1, A2 of docs/DESIGN.md, "The Rechner agent")
- `agent/` holds the agent copied from JulOS `next/src/JulOS/AgentFiles` (origin/dev, agent 0.13.0) and renamed: `rechner-agent.py` (0.14.0), `rechner-agent-helper.py`, `rechner-clip.py`, `install-agent.sh`; Python tests in `agent/tests` (the 9 JulOS test files, adapted, plus `test_processes.py`). Run from `agent/`: `python3 -I -m unittest discover -s tests -t tests` (run as a normal user with `SUDO_USER=`; as root the desktop-branch installer tests find no user, and `test_the_user_service_is_an_option_...` needs systemd: both also fail in JulOS under the same conditions). The old `install-host-agent.sh` and `install-linux-agent.sh` shims are not copied. Description, words, paths and the migration: `docs/AGENT.md`.
- The link protocol is unchanged (the hello and enrolment fields are the same; self-update accepts `/agent-files/rechner-agent.py` and the old `/agent-files/julos-agent.py`; `~/julos-uploads` keeps its name). Not checked against a running JulOS server.
- New read paths (no permission word, behind the existing capability `sysinfo`, so the hello has no new word): `GET /v1/host/processes` and `cpuPercent`/`cpuCores` in sysinfo.
- Mapping into the app (slice 3, not done): `IHostSource` is unchanged. A real source maps the agent's process row `{pid, ppid, name, user, state, cpu, rss, threads, start, nice, cmd}` to `ProcessInfo` (`Cpu` = cpu, `RamMb` = rss / 1 MiB, `UptimeMinutes` = (now - start) / 60, `Command` = cmd, `Depth` from the parent chain, `State` from the letter) and `cpuCores` to the `CoreGrid` values of `PerformanceData`. The agent does not give `Origin` (service, container, user: derive from the parent chain or the services list), disk read/write per process, open files or a CPU series (the sampler keeps its own). Command lines may hold secrets in arguments: show them only to the signed-in person, never log them.
- Not verified: a run on a real machine (host or desktop), the real installer run and the migration (root, systemd; only `--dry-run` is tested), the link against a JulOS server, `shellcheck` (not installed here).
- Next: A3 (install and update from the app), A4 (link server in the app), A5 (JulOS drops its copy; needs the JulOS thread).
