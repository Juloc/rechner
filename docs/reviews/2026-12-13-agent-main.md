# Review: agent/rechner-agent.py — branch agent-wake (worktree rechner-wt-agent)

1. :3150 (on_text 3203, except list 3124) — server text frame whose JSON is not an object ([] / 1 / "x") or deeply nested (RecursionError) → m.get AttributeError not caught by Link.run (only WsError/OSError/SSLError/ValueError). Desktop: link thread dies silently, never reconnects, status stays "verbunden". Host: process ends. medium, sure.
2. :2132/2155 — with wol-any the rate limit is per MAC only; changing MAC each time sends without limit; _WOL_LAST grows one entry per MAC forever. No global limit. medium, sure.
3. :2132-2155 — check and set of _WOL_LAST not under a lock; parallel worker threads pass the 5 s check at once. low, sure.
4. :860-884, 2066-2088 — IPv4 on a bridge (Proxmox vmbr0, br0): bridge skipped, physical card has no address → nics[].ipv4 empty, wol_networks() empty → wol-any sends only to 255.255.255.255 unbound (default-route iface). medium, likely.
5. :2142 — file target without BROADCAST goes to 255.255.255.255 from an unbound socket; with several networks only the default-route interface; answer sent:true. low, likely.
6. :643-651 — any line starting with `wol` grants the word, even a malformed target line; doc says bad line ignored; hello shows wol. low, sure.
7. :2040 — inet_aton accepts hex/octal octets; such BROADCAST passes, sendto does a DNS lookup → 500. Root's own file. low, likely.
8. :654-665 — ownership check os.stat(path) then separate open by path (not fstat), follows symlinks, parent folder unchecked, path from env RECHNER_AGENT_PERMISSIONS. Matters for words the agent enforces alone: docker.*, logs.container, wol. low, sure.
9. :672-679 (args 146-147) — --allow-updates/--allow-reboot add words without the root file, against comment at 655; helper refuses anyway → hello/health claim rights that fail. Dead-ish. low, likely.
10. :3301-3322 — update ignores WRITE_LOCK: an update during a running action (apt upgrade, docker pull) execs the agent mid-job; job ends "interrupted", result lost while helper's apt continues. medium, sure.
11. :590-592 — version from message may be 1.2.3-dev.1 but file check needs digits.dots exact equality → dev pre-release never self-installs (422), downloaded each time. low, sure.
12. :567-600 — sha256 arrives over the same link as the URL: guards transfer damage only. Info, by design.
13. :3230 — cancel for any id adds to self.cancelled; only removed when a pull/put with that id runs → unbounded growth. low, sure.
14. :2744 — local Unix socket: Content-Length -1 → rfile.read(-1) blocks; non-numeric → ValueError, dropped. Same user only. low, sure.
15. :2292 — docker pull reads at most 4 MiB of progress, then closes; error check sees only the start; may answer ok/updated:false for unfinished pull. low, unsure.
16. :1552, 1251-1267 — /v1/host/processes needs no word and sends command lines (200 chars) incl. possible passwords to the server. Documented decision. low.
17. :1841 — error-code pattern ends with $ not \Z, against rule at 1565; duplicated with \Z at 2012, 2398. low, sure.
Dup: permission check pattern repeated (2411, 2426, 2386, 2114, 2128); unit validation repeated act_service vs act_logs_unit (2162-2172 vs 2180-2188); virtual-NIC prefix lists differ read_netdev (840) vs VIRTUAL_NIC_PREFIXES (847).
