-- was there ever a till here? Then a door that was not told where it is deletes nobody who may have coins (DEL-6). One row or none, and it never goes
create table door.till_known (one bool primary key default true check (one));
grant select, insert on door.till_known to door;
-- a place that has been running: whoever has coins has a purse
insert into door.till_known (one) select true where exists (select from till.purse);
-- in the journal too, as the program writes it: a copy from before the till must hear of it
insert into shell.journal (id, at, kind, body) select gen_random_uuid(), now(), 'buyer', '{"account":"00000000-0000-0000-0000-000000000000","hash":"","till":true}' from door.till_known;
