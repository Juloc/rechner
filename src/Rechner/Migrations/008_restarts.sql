-- The restarts of machines Rechner ordered: one row per restart. The id is also the job number at the agent. A person reads the rows of a machine only when it is in their own list (docs/DECISIONS.md).
-- At most one row per machine is open (state running).
create table restarts (
  id          uuid primary key,
  host_id     text not null,
  sub         text not null,
  started_by  uuid not null,
  started_at  timestamptz not null,
  ended_at    timestamptz,
  state       text not null default 'running' check (state in ('running', 'done', 'partial', 'failed')),
  code        text,
  check ((state = 'running') = (ended_at is null))
);
create unique index restarts_open on restarts (host_id) where state = 'running';
create index restarts_host on restarts (host_id, started_at desc);
