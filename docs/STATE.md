# State

As of 27 Dec 2026.

## What runs

- v0.2.0-dev.15, since 26 Dec 2026.
- Overview in two columns ("Now", "Soon"), performance with history, processes, services, updates (apps, agents, system packages) with skip, restart and shut down.
- Agent 0.18.0 in `agent/`.

## Open

- "Update all" takes the agents only; the apps come back when the docker app says all of them may be updated together.
- The agent was never verified on a real machine: installer, migration from the old agent, link to a JulOS server.
- The agent does not give disk throughput, size and source of a package, boot start and memory of a service, CPU clock.
- The store text in README.md still says the first version only looks.

## Next

- Install and update the agent from this app, then a link without JulOS (`docs/DESIGN.md`, steps A3 to A5).
- Check whether all confirmed fixes of the review of 13 Dec are in (the list is in git history, `docs/reviews/`).
