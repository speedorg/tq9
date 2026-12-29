-- how far the door has told the cities what the till took back (OUT)
create table communities.told (one bool primary key default true check (one), mark bigint not null default 0);
insert into communities.told default values;
grant select, update on communities.told to door;
