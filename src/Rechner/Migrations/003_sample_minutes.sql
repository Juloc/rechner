-- How many minutes a row really covers. A folded 5-minute row (step 5) may be made of fewer minutes (the machine was off or not read for some), and a mean over hours must weigh it by that, not by 5.
-- A minute row covers 1. Rows folded before this column existed are taken as full (5): their real count is not known any more.
alter table samples add column minutes smallint not null default 1 check (minutes between 1 and step);
update samples set minutes = 5 where step = 5;
