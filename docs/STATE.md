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
