-- what the till took back, for the cities (OUT). "looks" is the number of this person's looks: it rises only when something was taken from him
create table till.change (n bigint primary key, account uuid not null references till.purse, looks bigint not null, entry uuid not null references till.journal, at timestamptz not null);
create index change_account on till.change (account, looks);
-- one row, held until the act is over: so the change with the higher number is never seen first. "first" is above every number of an earlier life. "lost": when the journal was last lost; what was bought with older coins may be missing here
create table till.out (one bool primary key default true check (one), first bigint not null default 0, last bigint not null default 0, fetched bigint not null default 0, lost timestamptz);
insert into till.out default values;
grant select, insert on till.change to till;
grant select, update on till.out to till;
-- how far the door has told the changes on
create table communities.told (one bool primary key default true check (one), mark bigint not null default 0);
insert into communities.told default values;
grant select, update on communities.told to door;
-- news that stands in no journal of ours: the till's journal brings it back
alter table communities.news alter column entry drop not null, add column taken bigint;
-- does the program of this city know the news "looks-changed"?
alter table communities.community add column knows_looks bool not null default false;
