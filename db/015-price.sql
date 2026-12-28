-- TILL-16: any whole number of coins instead of packs. The price of the smallest step of coins, for each currency, in its smallest unit ("cents" all over the till).
-- A new table is a new number, put in as a whole in one transaction; the highest number counts. The till can only read it, so an old table never changes
drop table till.pack;
create table till.price (
    no bigint not null check (no > 0), currency text not null check (currency ~ '^[A-Z]{3}$'),
    coins bigint not null check (coins between 1 and 10000), amount bigint not null check (amount between 1 and 1000000000),
    unit bigint not null default 1 check (unit > 0), check (amount % unit = 0), primary key (no, currency)      -- unit: the shop takes only whole multiples of this
);
grant select on till.price to till;
-- the order keeps for ever what it was made with. No order was ever made outside of tests: old rows are not carried over, this stops instead.
-- tax and charged_at: in the words of the shop, once it has the money. cents = net + tax
alter table till.orders drop column pack, drop constraint orders_cents_check, add check (cents between 1 and 10000000000000),
    add column country text not null, add column currency text not null, add column price_no bigint not null, add column tax bigint check (tax between 0 and cents), add column charged_at timestamptz;
create index orders_price on till.orders (price_no);
create index orders_charged on till.orders (charged_at) where charged_at is not null;
-- TILL-19: the last line of the shop's report about each order, as it was said, also when our books do not know the order or cannot book the line
create table till.said (order_no text primary key, country text not null, currency text not null, cents bigint not null, tax bigint not null, back bigint not null, charged timestamptz, at timestamptz not null);
create index said_charged on till.said (charged) where charged is not null;
grant select, insert, update on till.said to till;
-- TILL-24: what is shut: way = one way of earning, country = one country
create table till.shut (what text not null check (what in ('way', 'country')), name text not null, shut bool not null, by_whom text not null, reason text not null, at timestamptz not null, primary key (what, name));
grant select, insert, update on till.shut to till;
