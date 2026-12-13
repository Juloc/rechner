# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- The history of the curves loses no minute when the database is away for a while or the app stops, starts the fast rounds as soon as you open Leistung, and weighs the 24-hour and 7-day curves by the minutes a row really holds. The service list shows failed services first.
- The machines come from JulOS (the hosts door and the agent door, rights `hosts` and `agent`) when Rechner is connected to it; the made-up machines only in development, and a production installation without JulOS says so.
- Every page says why it has nothing to show: no JulOS, not permitted, JulOS does not answer, JulOS does not know you, no agent, agent not connected, agent too old, an agent that refuses or does not answer.

## 0.1.0

- Made from base 2.0.0-dev.27 with `new-app.sh`.
