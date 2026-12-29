-- TILL-16: any whole number of coins. The price of the smallest step of coins, for each currency, in its smallest unit ("cents" all over the till).
-- A new table is a new number, put in as a whole in one transaction; the highest number counts. The till can only read it, so an old table never changes
create table till.price (
    no bigint not null check (no > 0), currency text not null check (currency ~ '^[A-Z]{3}$'),
    coins bigint not null check (coins between 1 and 10000), amount bigint not null check (amount between 1 and 1000000000),
    unit bigint not null default 1 check (unit > 0), check (amount % unit = 0), primary key (no, currency)      -- unit: the shop takes only whole multiples of this
);
grant select on till.price to till;
-- the order keeps for ever what it was made with. Nothing in them = made from a pack. tax and charged_at: in the words of the shop, once it has the money
alter table till.orders add column country text, add column currency text, add column price_no bigint, add column tax bigint, add column charged_at timestamptz,
    drop constraint orders_cents_check, add constraint orders_cents check (cents between 1 and 10000000000000) not valid,
    add constraint orders_priced check ((price_no is null) = (currency is null) and (price_no is null) = (country is null)) not valid, add constraint orders_tax check (tax between 0 and cents) not valid;
