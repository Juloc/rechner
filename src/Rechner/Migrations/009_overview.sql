-- How full each disk was, one row per machine, disk and day (400 days): the columns of "Disks" and "full in N days". Like samples it belongs to the machine, not to a person (docs/DECISIONS.md).
create table disk_days (
  host_id  text not null,
  mount    text not null,
  day      date not null,
  used_gb  double precision not null,
  total_gb double precision not null,
  primary key (host_id, mount, day)
);
create index disk_days_day on disk_days (day);
-- "Later": a need a person put off, with how pressing it was and its value then, so it comes back early when it gets worse (DATA-03: every statement names the person).
create table need_later (
  user_id uuid not null,
  need_id text not null,
  level   smallint not null,
  value   double precision not null,
  until   timestamptz not null,
  primary key (user_id, need_id)
);
