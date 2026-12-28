-- TILL-21: what came or went without his doing, until he says "seen". n = the order in which it came
create table till.waits (n bigint generated always as identity, account uuid not null references till.purse, why text not null check (why in ('gift', 'found', 'back')), lot bigint not null, coins bigint not null check (coins > 0),
    ended text[] not null, at timestamptz not null, primary key (account, why, lot));
create index waits_list on till.waits (account, n);
grant select, insert, delete on till.waits to till;
-- the wish to give it back is his own: then its end is no news to him
alter table till.lot add column his_wish bool not null default false;
grant update (his_wish) on till.lot to till;
