# State

Slice 1 (read only, stand-in machines) is built. Handing over:

## Done
- Pages: Übersicht `/`, Leistung `/leistung`, Prozesse `/prozesse` (list/tree, search, filters, sort, side panel, row menu), Dienste `/dienste`, Updates `/updates` (machine as group, "Kopie vorher", selection pill), `/soon/{what}` (every action: "Kommt in V1.1"), Settings.
- Data: `Integrations/IHostSource` with `FakeHosts` (four machines, deterministic per minute). Services are read only (`Service/Hosts/`).
- All pages work without script; the page budgets pass; pure tests in `tests/Rechner.Tests/RulesTests.cs`.

## Stopgaps (belong in base, CODE-07)
`Components/MachineBar`, `Tiles` (`StatTiles`, `PerfTiles`, `FactGrid`, `CoreGrid`), `Markup`, plus `Fmt` and `Tags` (formatting helpers) and their CSS in `Assets/app.css`.

## Base gaps
- Table tree: only two levels under a root (deeper rows are flattened).
- No app-level machine bar / machine switch; no five-box number strip.
- A small inline-markup component is missing (`Markup` here).
- Update list lead dots in the machine card show the base's default blue, not the graphite accent (not fixed).

## Not verified
- Docker build and `base/tools/check.sh`, the walkthrough run.
- Real machines: "Live" does not stream; values change on reload only. History ranges 1 Std./24 Std./7 Tage show a sentence.
- The right-click menu is wired but not tested with script in a browser.
- Page-wide counts come from the 15 sample processes.
