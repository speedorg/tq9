-- TILL-24: what is shut: way = one way of offering coins, country = one country
create table till.shut (what text not null check (what in ('way', 'country')), name text not null, shut bool not null, by_whom text not null, reason text not null, at timestamptz not null, primary key (what, name));
grant select, insert, update on till.shut to till;
