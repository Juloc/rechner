# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- The store can install Rechner: `store/install.json` (shared database, home network, asks JulOS for the rights `hosts` and `agent`), and a version tag builds the image `ghcr.io/juloc/rechner` (`.github/workflows/release.yml`).
- The machines come from JulOS (the hosts door and the agent door, rights `hosts` and `agent`) when Rechner is connected to it; the made-up machines only in development, and a production installation without JulOS says so.
- Every page says why it has nothing to show: no JulOS, not permitted, JulOS does not answer, JulOS does not know you, no agent, agent not connected, agent too old, an agent that refuses or does not answer.
- Agent 0.18.0: what the JulOS agent gained since it was copied is in this agent too. A machine with a desktop gets two agents, a sandboxed system service and a session agent without host rights (`--role host|desktop`); the installer takes one code for each (`--code-host`, `--code-desktop`) and hands it over through stdin; apps can set up to 4 Wake-on-LAN targets (`PUT`/`DELETE`/`GET /v1/host/wol/targets`; the root-owned permissions file always wins, only private broadcast addresses); moving over from `julos-agent` also keeps both roles, the wake targets and their lines in the permissions file, and a second run changes nothing.
- Agent 0.17.0: the agent can end, force-end and re-prioritise a process with the new permission word `processes` (`POST /v1/host/process/end|kill|renice`; it needs the start time and Python 3.9+ with kernel 5.3+, never pid 1, the agent itself or kernel threads), and it lists its network cards (`nics`) and can send a Wake-on-LAN packet into its home network with the new words `wol` and `wol-any` (`POST /v1/host/wol`, same shape as JulOS 0.14.1; targets come from the permissions file). Words are never on by default. Security fixes of the agent and its root side: root never follows links in the user's folder, the process actions signal through a pidfd and refuse thread ids, the helper answers only the agent's user and needs a readable socket peer, the sleep units need the word `reboot`, the agent's own units are refused for every operation, the permissions file is opened once without following links, the local socket limits its request body, the Wake-on-LAN form for any address is rate-limited together, and a re-run of the installer keeps what an earlier run set (the installer needs Python 3.9). Removed: the agent's own options `--allow-updates` and `--allow-reboot` (the installer writes the words). An update through the link is refused (409 busy) while a write action runs.

## 0.1.0

- Made from base 2.0.0-dev.27 with `new-app.sh`.
