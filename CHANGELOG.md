# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- Long windows scroll on a phone, a loading bar in the JulOS window, right click wherever there is a menu, no letter behind app pictures
- The icon of the app is the family's picture everywhere, and the bar over its window has the page's colour (base 2.0.1-dev.192)
- Whoever loses access loses it here at once: devices, keys, links and what runs in the background
- A person whose access ends has no machines asked for any more
- The agent installs an update only when it is signed for a released version (agent 0.19.0); older agents take this one version as before, and a machine without OpenSSH keeps its agent
- Several accounts on one computer: switch between them from the desk; every app shows only the person at the desk
- A page no longer fails now and then right after somebody clicked on; the newest shared parts
- A turned phone keeps the phone view, ways out of an app stay inside the desk, an open page notices a new version
- Language, light or dark, colour, density and time zone come from JulOS; each may still be set here
- In JulOS on a phone a reload brings back this page, pulling down reloads only this app; a search in a list starts with Enter or the magnifier
- New framework: calmer pages that no longer move while they load, and the next page can be used at once
- Every page has one list of actions at every width, no press changes a page by script, dialogs are windows over the page, phone messages arrive at once
- Pages no longer move while they load on a slow connection, and no page goes through a service worker any more; notifications stay.
- The app keeps its bar of places inside JulOS on a phone; wide windows on a computer.
- The newest shared base (2.0.1-dev.135): when JulOS refuses a permission, the page says why instead of showing the same page again.
- Fixed: "Check for updates", skipping and showing an update again gave no notice when nothing on the page changed (base 2.0.1-dev.124).
- An arrow before the heading leads back; in a window of a desk it stands in the title bar. A page of an update shows one way back instead of two (base 2.0.1-dev.119).
- A process opened from a searched, filtered or sorted list keeps that list when the panel closes.
- A restarted service says that the restart is ordered. Skipping and showing an update again says so in the list.
- Fixed: "Skip" on the page of an update changed nothing on the screen.
- A machine that sent no list of processes or services says so instead of "nothing matches".
- The key that stops a service shows the stop sign, its restart the restart sign, and "Show it again" an undo arrow.
- The window of a full disk no longer promises that the machine keeps running: what lies on the disk may stop, on a Proxmox host the machines whose disk lies there.
- Fixed: opened from the home screen of a phone the app showed the sign-in although the person was signed in (base 2.0.1-dev.106).
- For development: `?case=kernel` shows the made-up machines with a waiting system kernel.
- A container is not counted as a second machine: it says which machine it runs on, and it cannot be restarted or shut down from here.
- A full disk is said in plain words (system disk, boot area or the disk by its name), and "Ansehen" opens a window that says how much is free, what happens when it is full and what helps.
- A Proxmox host that needs a restart has the key "Neu starten" on the first page and its own row on the updates page; the agent's own word tells that it is Proxmox, not only the name of the system.
- The restart icon in the table and in the bar of a machine is a round arrow, not the sign of "update".
- A waiting new system kernel is one entry with one key, "Neu starten", on the first page and on the updates page. Every restart of such a machine asks the same question and puts the kernel in first. The security entry counts only what an update can install now.
- The first page says in one line how everything stands and lists what needs you in two columns, "Now" and "Soon": full disks (with how many days are left), security updates, machines that do not answer, hot machines, failed services, a long high load and a waiting restart. Each row has its key (look, update, restart) and "Later", which puts it off for a day and brings it back early when it gets worse. Below: four numbers with the last hour and the table of the machines, where a warning shows exactly when something is listed.
- A machine that other machines, Docker or maybe JulOS run on cannot be shut down from here, and a machine that does not say what runs on it neither: a lock and a short sentence stand in place of the key. The restart stays.
- The number at "Updates" is right from the start of the app, not only after the updates page was opened.
- Fixed: Performance ended in an error when the chosen tile was itself a warning, for example a memory that is almost full.
- The small columns under processor, memory and disks stand on a scale from 0 to 100 %, so a share is as high as it is; the net fills to its highest value.
- A machine can be shut down or restarted and a failed service restarted from the page, each with a question first; each order stands in your history. The icons above a machine and beside a service lead to the same questions. More than two failed services are one row. This needs the new right to act (administrators have it).
- The filters of processes, services and system packages are one line with the chosen name in it.
- On the updates pages every press stays where it is: the progress runs in the key itself (waiting, running with its share, done, try again), "Update all agents" says how far it is, a restart and the system packages are confirmed over the list, and skipping no longer reloads the page.
- "Update all" takes the agents alone and says so. An app is started from its own row until the docker app can take all of them together.
- Overview, Performance, Processes and Services change their numbers by themselves, without a reload: every 10, 5, 5 and 30 seconds, only while the page is looked at. Rows of the processes keep their places until the page is opened again or a column is clicked. A machine that goes off is shown as off, without "Live" above it, and only the machine that is shown is asked. In the list of processes an ended one stays in its row, dimmed, until a new one takes the place.
- The overview leads to JulOS to add a machine, and from each row to its name, its agent and its removal: JulOS keeps the one list of the machines.
- The question before a restart says how many packages go in first when a kernel waits.
- The app is called Machines in English and Rechner in German (the id, the address and the repository stay for now).
- An app update is only offered when it is newer than the version that really runs on the machine: an app rolled out past the store could be offered an older one. Such an app has no key ("Not from the store"): the store would write its own recipe over the file on the machine. When what runs cannot be read, no app update starts.
- The restart key was missing on a machine that has only the system service (no session agent): JulOS passes the question for its permission words to nobody there. The restart is offered now, and the agent itself refuses what its file does not allow.
- The notice that apps and agents are missing leads to the store of JulOS, where the right is given. On a phone two long versions show the new one whole.
- A machine that needs a restart has its own row in the updates list. It leads to one question, the machine is restarted through its agent, and the row follows it until it is back. Agents without this path and Proxmox machines get none.
- Clear signs: updating is the round arrow, skipping a version the cross, looking for updates the magnifier, a waiting restart the power sign.
- English addresses: `/performance`, `/processes` and `/services`; the German ones of before lead there. The made-up data of the development set is English too.
- After an install that left only a new kernel behind the list says so, and it no longer counts as an open update. An install ends at the time the machine says, also when Rechner could read it only later.
- A host of other machines (Proxmox) says so before its packages are installed: a restart afterwards takes all of them away.
- Rights given in JulOS after the install ("Grant" on the tile) count at once: what the key may do is JulOS's answer to each call, no longer this app's record of the connect.
- Agent 0.18.1: half set up packages are reported (read with `dpkg-query`; `dpkg --audit` needs root), and the update list says whether it knows (`brokenKnown`).
- The updates pages look like the agreed design: the family's pictures, apps and JulOS under the machine they run on, a card for a machine that is up to date, what was updated lately, what is new and the safety net beside each other, and "Check for updates" behind the dots.
- System packages of a machine can be installed from the app: one button, a question that says what happens, and the five steps while it runs. Rechner never restarts a machine; "Update all" leaves system packages out.
- The system package question counts only what goes in, names what stays back, and refuses when apt would remove packages or space is short. Half set up packages can be repaired from the page. An outcome nobody knows is called unknown, not failed, and turns into done when a later reading shows it.
- Every machine's package lists are refreshed once a day, so the page does not show a stale "nothing to update". A machine that does not allow it says so.
- The badge of the menu shows the same number as the page; the restart tag stands only where a machine or JulOS restarts; the safety net says what is kept and what happens when an update goes wrong.
- Updates: one list of everything that waits, by machine, with a button per update and one for all, and a page per update with its five steps live. It needs the right `updates` at JulOS (connect again); without it the system packages stay.
- The store can install Rechner: `store/install.json` (shared database, home network, asks JulOS for the rights `hosts`, `agent` and `updates`), and a version tag builds the image `ghcr.io/juloc/rechner` (`.github/workflows/release.yml`).
- The machines come from JulOS (the hosts door and the agent door, rights `hosts` and `agent`) when Rechner is connected to it; the made-up machines only in development, and a production installation without JulOS says so.
- Every page says why it has nothing to show: no JulOS, not permitted, JulOS does not answer, JulOS does not know you, no agent, agent not connected, agent too old, an agent that refuses or does not answer.
- Agent 0.18.0: what the JulOS agent gained since it was copied is in this agent too. A machine with a desktop gets two agents, a sandboxed system service and a session agent without host rights (`--role host|desktop`); the installer takes one code for each (`--code-host`, `--code-desktop`) and hands it over through stdin; apps can set up to 4 Wake-on-LAN targets (`PUT`/`DELETE`/`GET /v1/host/wol/targets`; the root-owned permissions file always wins, only private broadcast addresses); moving over from `julos-agent` also keeps both roles, the wake targets and their lines in the permissions file, and a second run changes nothing.
- Agent 0.17.0: the agent can end, force-end and re-prioritise a process with the new permission word `processes` (`POST /v1/host/process/end|kill|renice`; it needs the start time and Python 3.9+ with kernel 5.3+, never pid 1, the agent itself or kernel threads), and it lists its network cards (`nics`) and can send a Wake-on-LAN packet into its home network with the new words `wol` and `wol-any` (`POST /v1/host/wol`, same shape as JulOS 0.14.1; targets come from the permissions file). Words are never on by default. Security fixes of the agent and its root side: root never follows links in the user's folder, the process actions signal through a pidfd and refuse thread ids, the helper answers only the agent's user and needs a readable socket peer, the sleep units need the word `reboot`, the agent's own units are refused for every operation, the permissions file is opened once without following links, the local socket limits its request body, the Wake-on-LAN form for any address is rate-limited together, and a re-run of the installer keeps what an earlier run set (the installer needs Python 3.9). Removed: the agent's own options `--allow-updates` and `--allow-reboot` (the installer writes the words). An update through the link is refused (409 busy) while a write action runs.

## 0.1.0

- Made from base 2.0.0-dev.27 with `new-app.sh`.
