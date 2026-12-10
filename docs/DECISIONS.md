# Decisions

Small decisions of this app, one sentence with its reason (a SHOULD rule not followed is written here with its reason).

- **The table `samples` has no owner column (DATA-03).** The machines belong to the installation, not to a person: everybody with the permission `rechner.read` sees the same machines, so there is no row of a person to keep apart from another's. If machines ever belong to people (a second owner), the table gets the owner and every statement names it, in a new migration.
- **The sampler writes through `Logic/SampleLog` in its own transaction, not through a service (SVC-01).** A worker has no request, caller or permission to run a service with; like the base's own workers it opens its scope and calls the logic with it. Pages and the history read go through `ReadPerformance`.
- **Folded rows are 5 minutes, a chart's places are 1, 10 or 60 minutes.** Rows are folded once at 24 hours (the table stays at about 1 440 + 2 016 rows per machine); the curve of a range is made of whole rows by the same weighted mean (`SampleMath.Bucket`), so a day has 144 and a week 168 places and the page stays small.
- **Disk and network are the machine's total in the history.** The table has one disk and one network pair per machine, so the two disk tiles show the same history (the page says so under it).
