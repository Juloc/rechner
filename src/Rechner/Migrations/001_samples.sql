-- The history of the curves (docs/DESIGN.md, slice 2): one row per machine and minute; rows older than 24 hours are folded into 5-minute rows (step 5) and deleted after 7 days.
-- A machine belongs to the whole installation, not to a person (the permission rechner.read decides who may look), so there is no owner column (DATA-03; docs/DECISIONS.md).
create table samples (
  host_id     text not null,
  minute      timestamptz not null,
  step        smallint not null default 1 check (step in (1, 5)),
  cpu         double precision not null,
  mem         double precision not null,
  disk_read   double precision not null default 0,
  disk_write  double precision not null default 0,
  net_in      double precision not null default 0,
  net_out     double precision not null default 0,
  temp        double precision,
  primary key (host_id, minute)
);
-- the folding and the cleaning look for rows by their time alone
create index samples_minute on samples (minute);
