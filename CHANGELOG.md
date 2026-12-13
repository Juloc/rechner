# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- The machines come from JulOS (the hosts door and the agent door, rights `hosts` and `agent`) when Rechner is connected to it; the made-up machines only in development, and a production installation without JulOS says so.
- Every page says why it has nothing to show: no JulOS, not permitted, JulOS does not answer, JulOS does not know you, no agent, agent not connected, agent too old, an agent that refuses or does not answer.
- Agent 0.15.0: with the new permission word `processes` (never on by default) the agent can end, force-end and re-prioritise a process through its root helper (`POST /v1/host/process/end|kill|renice`); never pid 1, the agent itself, kernel threads, and a changed start time is refused.
- Agent 0.16.0: sysinfo lists the network cards with their hardware address (`nics`), and with the new permission words `wol` and `wol-any` (never on by default) the agent can send a Wake-on-LAN packet into its home network (`POST /v1/host/wol`; same shape as JulOS 0.14.1: named targets from the permissions file, plus a hardware address that only goes to this machine's own networks).
- Agent: security fixes of the root side (installer, root helper, clipboard helper): root never follows links in the user's folder, the process actions signal through a pidfd and need the start time, the helper answers only the agent's user, and a re-run of the installer keeps what an earlier run set.

## 0.1.0

- Made from base 2.0.0-dev.27 with `new-app.sh`.
