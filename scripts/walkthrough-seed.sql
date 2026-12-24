-- Rows for the walkthrough (tools/walkthrough.sh): run once in its throwaway database, after the test account exists.
-- Made-up data only (SEC-06). Rechner keeps no data of its own (the machines are the made-up ones of FakeHosts), so these are the rows of the base's own pages.
-- Three more people for the people pages: one active, one blocked, one invited who has no link any more (a link is a secret nobody can write into a file). Made-up names, no password and no key that anybody could use.
insert into users (id, name, password_hash, totp_secret, totp_confirmed, roles, state) values
  ('00000000-0000-7000-8000-0000000000a1', 'ines', '', '', true, array['owner'], 'active'),
  ('00000000-0000-7000-8000-0000000000a2', 'noor', '', '', true, array['owner'], 'blocked'),
  ('00000000-0000-7000-8000-0000000000a3', 'omar', '', '', false, array['owner'], 'invited');

-- Two connected apps for the list of connected apps (CONTRACT-03; the page exists only when the start app runs with --connect-demo): one live, one taken back. Made-up names and addresses; the key hashes are filler no key hashes to.
insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, revoked_at) values
  ('00000000-0000-7000-8000-0000000000c1', 'https://calendar.example', 'Calendar', 'https://calendar.example/connect/return', array['demo.read'], 'seed-filler-hash-not-a-key-1', now() - interval '3 days', null),
  ('00000000-0000-7000-8000-0000000000c2', 'https://notes.example', 'Notes', 'https://notes.example/connect/return', array['demo.read'], null, now() - interval '9 days', now() - interval '2 days');

-- What this app is connected to (CONTRACT-03, the asking half; the page /settings/connect): the hub (with the sign-in client and the AI connection its connect made) and another app. Made-up names and addresses; no key (the hub's key is the hub's setting).
insert into app_connections (id, origin, kind, name, base_url, key_sealed, scopes, app_id, signin_issuer, ai_base, linked_at) values
  ('00000000-0000-7000-8000-0000000000d1', 'https://hub.example', 'hub', 'hub.example', 'https://hub.example', null, array['ai', 'signin'], 'app-seed-1', 'https://hub.example', 'https://ai.example', now() - interval '2 days'),
  ('00000000-0000-7000-8000-0000000000d2', 'https://notes.example', 'app', 'notes.example', 'https://notes.example', null, array['notes.read'], 'app-seed-2', null, null, now() - interval '5 hours');

-- Four access tokens for the page of the tokens (1.3): a live one with all rights that was used, a live read-only one made by the administrator for another person, one that has ended, one that was taken back. Made-up names; the hashes are filler no token hashes to.
insert into access_tokens (id, user_id, name, hash, read_only, created_at, created_by, expires_at, last_used_at, revoked_at)
select t.id::uuid, coalesce(t.person_id, u.id), t.name, 'seed-filler-hash-not-a-token-' || t.n, t.read_only, now() - interval '20 days', u.id, now() + t.ends, t.used, t.revoked
from (values
  (1, '00000000-0000-7000-8000-0000000000e1', null::uuid, 'Claude on the laptop, with a name long enough to wrap on a phone', false, interval '70 days', now() - interval '3 hours', null::timestamptz),
  (2, '00000000-0000-7000-8000-0000000000e2', '00000000-0000-7000-8000-0000000000a1'::uuid, 'Reading list sync', true, interval '160 days', null::timestamptz, null::timestamptz),
  (3, '00000000-0000-7000-8000-0000000000e3', null::uuid, 'Old script', false, interval '-2 days', now() - interval '12 days', null::timestamptz),
  (4, '00000000-0000-7000-8000-0000000000e4', null::uuid, 'Test token', true, interval '30 days', null::timestamptz, now() - interval '1 day')
) as t(n, id, person_id, name, read_only, ends, used, revoked)
cross join (select id from users order by created_at limit 1) as u;

-- What an AI may do without asking, and what it did (1.3, TOOL-03): the first person freed one tool and set another to "do it and tell me"; the history holds five calls of the tool door (a read, a freed write, a write that was done and told and can be undone,
-- one that was undone, and a delete that had to ask). Made-up names and ids; the ids name no entry.
insert into freed_tools (user_id, tool, mode, freed_at)
select u.id, t.tool, t.mode, now() - interval '2 days' from (select id from users order by created_at limit 1) u,
  (values ('create_item', 'free'), ('set_item_done', 'do_and_tell')) as t(tool, mode);
insert into account_audit (at, user_name, event, detail, ip)
select now() - t.ago, u.name, t.event, t.detail, '192.0.2.10'
from (select name from users order by created_at limit 1) u,
(values
  (interval '5 hours', 'tool.call', 'via=token client=Claude_on_the_laptop tool=read_items result=ok'),
  (interval '4 hours', 'tool.call', 'via=token client=Claude_on_the_laptop tool=create_item result=ok mode=freed id=00000000-0000-7000-8000-0000000000f1'),
  (interval '3 hours', 'tool.call', 'via=token client=Claude_on_the_laptop tool=set_item_done result=ok mode=do_and_tell id=00000000-0000-7000-8000-0000000000f2'),
  (interval '2 hours', 'tool.call', 'via=token client=Claude_on_the_laptop tool=set_item_done result=ok mode=do_and_tell id=00000000-0000-7000-8000-0000000000f3'),
  (interval '90 minutes', 'tool.undo', 'of=0 tool=set_item_done'),
  (interval '1 hour', 'tool.call', 'via=token client=Claude_on_the_laptop tool=delete_item result=approval_needed')
) as t(ago, event, detail);
update account_audit set detail = 'of=' || (select id from account_audit where event = 'tool.call' and detail like '%0000000000f3%') || ' tool=set_item_done' where event = 'tool.undo' and detail = 'of=0 tool=set_item_done';

-- Notifications of the first person (SHELL-05, decision 399): three apps, one read, a warning and a danger one, a link and one without, one long body, so the page, the centre and the sheet are walked with a list in it. Made-up text.
insert into notifications (user_id, app, kind, title, body, link, level, created_at, read_at)
select u.id, t.app, t.kind, t.title, t.body, t.link, t.level, now() - t.ago, t.read_at
from (select id from users order by created_at limit 1) as u, (values
  ('rechner', 'item.done', 'One entry ticked off', 'Well done.', '/', 'ok', interval '5 minutes', null::timestamptz),
  ('rechner', 'backup.late', 'The backup is late', 'It has not run since yesterday evening; a long line so the row has to wrap on a phone and still reads well.', '/settings', 'warn', interval '3 hours', null),
  ('calendar', 'sync.failed', 'The calendar could not be read', 'The address answered with an error.', 'https://calendar.example/status', 'danger', interval '1 day', null),
  ('notes', 'note.shared', 'A note was shared with you', '', null, 'info', interval '2 days', now() - interval '1 day')
) as t(app, kind, title, body, link, level, ago, read_at);

-- Files for the file part (decision 407, the pages /files, /files/<id>/share and the list on the first entry): four made-up files, three attached to the first entry, one of the person alone, and one live link. No bytes are on disk for them (a download is not walked); the hashes are filler.
insert into files (id, user_id, owner_key, name, media_type, declared_type, size, sha256, created_at)
select ('00000000-0000-7000-8000-0000000000f' || n)::uuid, u.id,
       case when n <= 3 then 'item:00000000-0000-7000-8000-000000000001' else '' end,
       (array['receipt-march.pdf', 'photo of the tap.png', 'notes.txt', 'a-file-with-a-rather-long-name-that-has-to-wrap-on-a-phone-because-it-says-more-than-a-name-usually-does.zip'])[n],
       (array['application/pdf', 'image/png', 'text/plain', 'application/zip'])[n],
       (array['application/pdf', 'image/png', 'text/plain', 'application/zip'])[n],
       (array[184320, 2411724, 1536, 73400320])[n], sha256(convert_to('seed-file-' || n, 'UTF8')), now() - make_interval(hours => n * 5)
from generate_series(1, 4) as n, (select id from users order by created_at limit 1) as u;
insert into file_links (id, file_id, user_id, token_hash, created_at, expires_at, max_downloads, downloads)
select '00000000-0000-7000-8000-0000000000f9'::uuid, '00000000-0000-7000-8000-0000000000f1'::uuid, u.id, sha256(convert_to('seed-link-not-a-token', 'UTF8')), now() - interval '1 day', now() + interval '6 days', 5, 2
from (select id from users order by created_at limit 1) as u;

-- The history of the curves (docs/DESIGN.md, slice 2): seven days of made-up readings of the three machines that are on, in the shape the app keeps them: minute rows for the last 24 hours, 5-minute rows before.
-- The levels are those of the stand-in machines (Integrations/FakeHosts.cs): a day that rises in the afternoon, slow waves, noise and now and then a stretch of more load. Dev only: a real installation fills the table by itself.
insert into samples (host_id, minute, step, cpu, mem, disk_read, disk_write, net_in, net_out, temp)
select h.id, g.t, g.step,
  greatest(0.5, least(100, h.cpu + h.cpu_swing * (0.5 * d.day + 0.3 * sin(d.n / 30.0 + h.k) + 0.2 * (random() * 2 - 1) + case when sin(d.n / 20.0 * 1.7 + h.k * 3) > 0.9 then 2.5 else 0 end))),
  greatest(1, least(99, h.mem + h.mem_swing * (0.6 * sin(2 * pi() * d.n / 4320.0 + h.k) + 0.3 * sin(d.n / 60.0 + h.k) + 0.1 * (random() * 2 - 1)))),
  h.disk * greatest(0.1, 0.55 + 0.35 * d.day + 0.2 * (random() * 2 - 1)) * 0.6,
  h.disk * greatest(0.1, 0.55 + 0.35 * d.day + 0.2 * (random() * 2 - 1)) * 0.4,
  h.net * greatest(0.1, 0.55 + 0.35 * d.day + 0.2 * (random() * 2 - 1)) * 0.66,
  h.net * greatest(0.1, 0.55 + 0.35 * d.day + 0.2 * (random() * 2 - 1)) * 0.34,
  h.temp + 1.5 * (random() * 2 - 1) + 0.12 * h.cpu_swing * d.day
from (values ('heim', 1, 23.0, 14.0, 28.4, 3.0, 16.0, 2.1, 54.0), ('werk', 2, 6.0, 5.0, 85.0, 3.0, 3.0, 0.4, 47.0), ('pve', 3, 90.0, 7.0, 79.7, 4.0, 33.0, 6.3, 78.0)) as h(id, k, cpu, cpu_swing, mem, mem_swing, disk, net, temp)
cross join (
  select t, 1 as step from generate_series(date_trunc('minute', now()) - interval '23 hours 59 minutes', date_trunc('minute', now()) - interval '1 minute', interval '1 minute') as t
  union all
  select t, 5 from generate_series(to_timestamp(floor(extract(epoch from now() - interval '7 days') / 300) * 300) + interval '5 minutes', to_timestamp(floor(extract(epoch from now() - interval '24 hours') / 300) * 300) - interval '5 minutes', interval '5 minutes') as t
) g
cross join lateral (select extract(epoch from g.t) / 60.0 as n, sin(2 * pi() * ((extract(epoch from g.t)::bigint / 60) % 1440 - 540) / 1440.0) as day) d
on conflict (host_id, minute) do nothing;

-- one finished install of system packages on the machine where nothing waits, so the page of its packages shows its steps (Rechner.Updates.SystemRun)
insert into system_updates (id, host_id, sub, started_by, started_at, ended_at, packages, done, total, state, code, restart)
values ('00000000-0000-7000-8000-0000000000f1', 'werk', '', '00000000-0000-7000-8000-0000000000a1', now() - interval '2 hours', now() - interval '1 hour', '[]', 5, 5, 'done', 'ok', true);

-- A few days of the disks of the made-up home server, so the first page says how long its disks last (Rechner.Hosts.MachineMemory reads them).
insert into disk_days (host_id, mount, day, used_gb, total_gb)
select 'heim', d.mount, current_date - g, d.used - d.grows * g, d.total
from (values ('/', 212.0, 0.3, 480.0), ('/backup', 1860.0, 25.0, 2000.0)) as d(mount, used, grows, total), generate_series(0, 6) as g
on conflict (host_id, mount, day) do nothing;
