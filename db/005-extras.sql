-- Extra coins: a share on top of an order while a campaign runs, and vouchers that staff write. An extra is a lot without an order, like a gift.
create table till.campaign (name text primary key, share int not null check (share between 1 and 100), from_day date not null, to_day date not null);
create table till.extra (order_id bigint not null references till.orders, campaign text not null references till.campaign, lot bigint not null references till.lot, coins bigint not null check (coins > 0));
create index extra_order on till.extra (order_id);
-- a voucher is used once; the row of its use is what refuses the second one
create table till.voucher (code text primary key, coins bigint not null check (coins between 1 and 50000), made timestamptz not null);
create table till.voucher_use (code text not null references till.voucher, account uuid not null references till.purse, lot bigint not null references till.lot, at timestamptz not null);
create index voucher_use_code on till.voucher_use (code);
grant select on till.campaign to till;
grant select, insert on till.extra, till.voucher, till.voucher_use to till;
