-- TILL-20: coins he found. The till keeps the limit for itself: one lot a day, and the sum of a month
create table till.found (account uuid not null references till.purse, day date not null, reason text not null, coins bigint not null check (coins > 0), lot bigint not null unique references till.lot, primary key (account, day));
grant select, insert on till.found to till;
