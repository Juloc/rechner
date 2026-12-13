-- The history of the actions that were run on a machine through the agent (docs/DESIGN.md, slice 5): one row per action, written after the agent answered (or JulOS did not).
-- A row belongs to the person who pressed the button (owner_id, DATA-03): every statement names it, so a person reads only their own history. The machine's name is kept as it was then.
create table actions (
  id          uuid primary key default gen_random_uuid(),
  owner_id    uuid not null,
  host_id     text not null,
  host_name   text not null,
  kind        text not null check (kind in ('reboot', 'poweroff', 'start', 'stop', 'restart')),
  target      text not null default '',
  started     timestamptz not null,
  result      text not null
);
create index actions_owner_started on actions (owner_id, started desc);
