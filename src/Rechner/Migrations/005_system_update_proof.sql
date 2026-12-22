-- What the follower saw of a machine after a run whose end nobody can tell: the reading it saw last (`seen`), since when it has not changed (`seen_at`), and whether the run is shown to be over.
alter table system_updates
  add column seen    text,
  add column seen_at timestamptz,
  add column over    boolean not null default false;
