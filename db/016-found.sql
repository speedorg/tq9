-- TILL-20: coins he found. The till keeps the limit for itself: one lot a day, and the sum of a month
create table till.found (account uuid not null references till.purse, day date not null, reason text not null, coins bigint not null check (coins > 0), lot bigint not null unique references till.lot, primary key (account, day));
grant select, insert on till.found to till;
-- the door has the line that keeps his number. In no journal: a till that forgets it asks for it once more, and never gives too early
alter table till.purse add column kept bool not null default false;
grant update (kept) on till.purse to till;
-- a day on which he got a pass. Told = the till has answered; the row goes a few days later
create table door.visit (account uuid not null, day date not null, coins bigint not null check (coins > 0), told bool not null default false, ask_at timestamptz not null, primary key (account, day));
create index visit_due on door.visit (ask_at) where not told;
grant select, insert, update, delete on door.visit to door;
