# Machines

See all your machines in one place: how busy they are, what runs on them, which services are up and which updates are waiting.

## What you get
- **Overview** of every machine with what needs your attention.
- **Performance** with tiles for processor, memory, disk and network, the cores and the biggest consumers.
- **Processes** as a list or a tree, with search, filters and a side panel with details.
- **Services** with their state and start behaviour.
- **Updates** of apps, JulOS agents and system packages in one list by machine; start one or all and follow its steps. System packages are listed, installing them comes later.

This first version only looks; changes (ending a process, restarting, installing) come with the next version. It works on a phone and without script.

## Install
Run it with Docker Compose next to its database:

    docker compose up -d --build

Then open http://localhost:8080 and create the first account.

More in [docs/](docs/).
