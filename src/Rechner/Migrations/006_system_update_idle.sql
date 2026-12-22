-- Since when the process list of a machine has shown no package program, for a run whose end nobody can tell.
alter table system_updates add column idle_since timestamptz;
