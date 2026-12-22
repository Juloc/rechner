-- The installs of system packages Rechner ordered: one row per install. The id is also the job number at the agent. The packages are written as they were before the order went out (the old versions noted).
-- A row belongs to a machine (its JulOS host id): a person reads the rows of a machine only when it is in their own list (docs/DECISIONS.md). At most one row per machine is open (state running).
create table system_updates (
  id          uuid primary key,
  host_id     text not null,
  sub         text not null,
  started_by  uuid not null,
  started_at  timestamptz not null,
  ended_at    timestamptz,
  packages    jsonb not null,
  done        integer not null default 0,
  total       integer not null,
  state       text not null default 'running' check (state in ('running', 'done', 'failed', 'unknown')),
  code        text,
  restart     boolean not null default false,
  confirmed   boolean not null default false,   -- the agent is known to have the job (it answered, or lists it)
  held        integer not null default 0,       -- packages still waiting after a job that ended well
  check ((state = 'running') = (ended_at is null))
);
create unique index system_updates_open on system_updates (host_id) where state = 'running';
create index system_updates_host on system_updates (host_id, started_at desc);
