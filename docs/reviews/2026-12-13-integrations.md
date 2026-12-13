# Review: integrations (JulosHosts, AgentMap, ChosenHosts, HubLink, HubPeople) — branch sync-base-2.0.0

1. JulosHosts.cs:233-240 (+152,156) — hosts door 200 with body >700 kB, no JSON, or no `hosts` array → Send returns Reached/200/default → DoorHosts(default) empty → page says NoHosts instead of Away (STATE promises Away for "no JSON"). medium, sure.
2. JulosHosts.cs:361-365 — one failed update check (504/429/busy) is stored with At=now, overwrites the last good list, Stale false for 10 min → updates page Unreadable and badge 0 for 10 min; comment at :370 says last result is kept. medium, sure.
3. JulosHosts.cs:243 (+Workers/Sampler.cs:33-35) — 1+M calls per person per snapshot every 5 s; sampler calls Hosts(person) per person so a shared machine is read once per person; AGENT-DOOR limits a key to 120 req/min → 429 → Unreadable on random machines, no backoff. medium, likely.
4. JulosHosts.cs:211-218, 254-257 — gate held for the whole Build incl. first update check (65 s each) → other pages and sampler of that person block up to ~90 s; no cancellation token passed (Current(), Connection(default), Ask(...,default)). medium, sure.
5. JulosHosts.cs:385 — fresh snapshot but stale update check → Updates() awaits RefreshUpdates machine by machine up to 65 s each, uncancellable. low, likely.
6. JulosHosts.cs:358, 386 — two Updates() at once with no stored check → second returns at once (_updating holds the id) and shows Unreadable while a check runs. low, likely.
7. JulosHosts.cs:224-226, 267-272, 374 — _warned and _round are the same set after Build; Warn from RefreshQuietly outside a build never logs (dead); during another build two threads mutate one HashSet without lock. low, sure/unsure.
8. JulosHosts.cs:412-417, 426-431 — two requests miss the cache together → two agent calls, TrackPid appends each process twice (doubled points). low, sure.
9. JulosHosts.cs:398 — >4000 processes → _pidSeries.Clear() on every reading, no process ever gets a line; ended processes only removed by the wipe. low, sure.
10. JulosHosts.cs:97-103, 33 — nothing removed from _procs, _services, _updates, _series, _net, _readers; command lines of removed machines / deactivated people stay in memory until restart. low, sure.
11. JulosHosts.cs:140 — stored key with an invalid token char → AuthenticationHeaderValue throws FormatException, not caught at :159 → page exception instead of HostProblem. low, likely.
12. JulosHosts.cs:53 — person ?? "" gives an empty hub_sub the same reader as "no person". low, unsure.
13. HubLink.cs:27,31-34; HubPeople.cs:16,31,36 — nullable tuple structs read/written by threads without lock/volatile → torn reads possible; duplicate base queries. low, unsure.
14. HubPeople.cs:27 — Known ignores the one-minute age that Sub checks → badge keeps a removed/deactivated sub until restart. low, sure.
15. ChosenHosts.cs:18-31 — _last one field for all callers, starts null → badge 0 for everyone until first awaited call. low, sure.
16. ChosenHosts.cs:29 — None() calls link.Open() again after Pick(); cache may flip in between → NotPermitted for one page. low, unsure.
Dup: JulosHosts.cs:412-418 and 426-432 same cache-then-ask block; ChosenHosts.Pick and JulosReader.Connection both decide on door.Ready.
