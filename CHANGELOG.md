# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- The machines come from JulOS (the hosts door and the agent door, rights `hosts` and `agent`) when Rechner is connected to it; the made-up machines only in development, and a production installation without JulOS says so.
- Every page says why it has nothing to show: no JulOS, not permitted, JulOS does not answer, JulOS does not know you, no agent, agent not connected, agent too old, an agent that refuses or does not answer.
- Agent 0.15.0: with the new permission word `processes` (never on by default) the agent can end, force-end and re-prioritise a process through its root helper (`POST /v1/host/process/end|kill|renice`); never pid 1, the agent itself, kernel threads, and a changed start time is refused.

## 0.1.0

- Made from base 2.0.0-dev.27 with `new-app.sh`.
