# Rechner: start here

All of a person's machines in one place: load, processes, services, waiting updates and what needs attention, with actions on them.

Built on the shared framework.

`base/` is a copy and is never edited here; a fault or a missing part is mended in the base repository. How an app is built: [base/START.md](base/START.md). What runs and what is open: [docs/STATE.md](docs/STATE.md).

## Special here

- `agent/` is the agent that runs on the machines, with a root helper: every change there is a security change; permission words decide what a machine allows (`docs/AGENT.md`).
- The data comes through JulOS (hub scopes `hosts`, `agent`, `updates`); the app's actions need `rechner.act`.
- What the agent does not report is shown as a dash or left out, never made up.
- A machine that other machines, Docker or JulOS may run on cannot be shut down from here.
- Docker apps belong to the docker app; host packages, kernel and the agent's own update belong here.

## Where things are

| Path | What |
|---|---|
| `src/Rechner/Integrations` | real data through JulOS and the stand-in machines |
| `src/Rechner/Logic` | needs, states, history rules |
| `src/Rechner/Workers` | the sampler and who is looking |
| `src/Rechner/Service` | one class per operation |
| `src/Rechner/Components` | the app's own parts |
| `src/Rechner/Migrations` | numbered SQL, only added |
| `agent` | the machine agent (Python), installer and its tests |
| `store/install.json` | the store entry |

## Look up when needed

- [docs/AGENT.md](docs/AGENT.md): what the agent does, permission words, migration from the old agent
- [docs/DESIGN.md](docs/DESIGN.md): design and slices
- [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md): build and test
- [docs/DECISIONS.md](docs/DECISIONS.md): why things are as they are

## Run and check

- Run: `docker compose up -d --build`; without Docker see [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).
- Test what you changed: `devq nice -n 10 dotnet test --project tests/Rechner.Tests/Rechner.Tests.csproj -- --filter-class "*<Name>*"` with `BASE_TEST_DB` set. All checks run on GitHub on every push to `dev`.
- Agent tests, from `agent/`: `python3 -I -m unittest discover -s tests -t tests`.
- Quick to the dev server, tests run beside it on GitHub; only what touches data, database, sign-in or rights, and a release, waits for green.
