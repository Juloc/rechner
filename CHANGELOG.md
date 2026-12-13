# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- The machines come from JulOS (the hosts door and the agent door, rights `hosts` and `agent`) when Rechner is connected to it; the made-up machines only in development, and a production installation without JulOS says so.
- Every page says why it has nothing to show: no JulOS, not permitted, JulOS does not answer, JulOS does not know you, no agent, agent not connected, agent too old, an agent that refuses or does not answer.

- Restart and shut down a machine, and start, stop or restart a service, now really run through the JulOS agent door. Each asks first on a page of its own (the button is the confirmation), and the answer says what happened or why not ("Der Agent erlaubt das nicht", no agent, not connected ...).
- A new permission `rechner.act` (only administrators have it); the actions of each person are written to a history ("Verlauf") that stands at the foot of the first page.

## 0.1.0

- Made from base 2.0.0-dev.27 with `new-app.sh`.
