# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- Agent 0.18.1: half set up packages are reported (read with `dpkg-query`; `dpkg --audit` needs root), and the update list says whether it knows (`brokenKnown`).
- The updates pages look like the agreed design: the family's pictures, apps and JulOS under the machine they run on, a card for a machine that is up to date, what was updated lately, what is new and the safety net beside each other, and "Check for updates" behind the dots.
- System packages of a machine can be installed from the app: one button, a question that says what happens, and the five steps while it runs. Rechner never restarts a machine; "Update all" leaves system packages out.
- The system package question counts only what goes in, names what stays back, and refuses when apt would remove packages or space is short. Half set up packages can be repaired from the page. An outcome nobody knows is called unknown, not failed, and turns into done when a later reading shows it.
- Every machine's package lists are refreshed once a day, so the page does not show a stale "nothing to update". A machine that does not allow it says so.
- The badge of the menu shows the same number as the page; the restart tag stands only where a machine or JulOS restarts; the safety net says what is kept and what happens when an update goes wrong.
- Updates: one list of everything that waits, by machine, with a button per update and one for all, and a page per update with its five steps live. It needs the right `updates` at JulOS (connect again); without it the system packages stay.
- The machines come from JulOS (the hosts door and the agent door, rights `hosts` and `agent`) when Rechner is connected to it; the made-up machines only in development, and a production installation without JulOS says so.
- Every page says why it has nothing to show: no JulOS, not permitted, JulOS does not answer, JulOS does not know you, no agent, agent not connected, agent too old, an agent that refuses or does not answer.

## 0.1.0

- Made from base 2.0.0-dev.27 with `new-app.sh`.
