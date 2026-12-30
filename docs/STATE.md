# State

Version 0.2.0-dev.23 (`Directory.Build.props`).

## What works

- Overview ("Now", "Soon"), performance with history, processes, services, updates (apps, agents, system packages) with skip; restart, shut down and restarting a failed service.
- Agent 0.19.0 in `agent/`; it updates itself only to a signed release ([AGENT.md](AGENT.md#signed-updates-agent-0190)).

## Open

- "Update all" takes the agents only; the apps come back when the docker app says all of them may be updated together.
- The agent does not give disk throughput, size and source of a package, boot start and memory of a service, CPU clock.
- Install and update the agent from this app, then a link without JulOS ([DESIGN.md](DESIGN.md), steps A3 to A5).

## Not checked

- The agent on a real machine: installer, migration from the old agent, link to a JulOS server.
