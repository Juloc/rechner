-- Updates a person put aside: for exactly the version that waits (system packages: the fingerprint of the set of waiting packages). A newer version or another set is not the one skipped and shows again.
-- One row per person and update; skipping never touches a machine.
create table update_skips (
  user_id     uuid not null references users (id) on delete cascade,
  item_id     text not null,
  version     text not null,
  skipped_at  timestamptz not null,
  primary key (user_id, item_id)
);
