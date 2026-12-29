-- TILL-19: the last line of the shop's report about each order, as it was said, also when we could not book it. charged = when the shop took the money, null = it has none
create table till.said (order_no text primary key, country text not null, currency text not null, cents bigint not null, tax bigint not null, back bigint not null, charged timestamptz, at timestamptz not null);
create index said_charged on till.said (charged) where charged is not null;
grant select, insert, update on till.said to till;
-- the report was read once from our first order on: from then on the table above has every line
alter table till.sales add column noted bool not null default false;
