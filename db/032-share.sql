-- SHARE: several people pay one thing together. What somebody pays towards it is a spending like any other, "held" as long as not everybody has paid
create table till.common (id uuid primary key, opener uuid not null references till.purse, request uuid not null, sku text not null, coins bigint not null check (coins > 0),
    place uuid not null,                                -- the community in which they know each other
    state text not null default 'open' check (state in ('open', 'whole', 'void', 'ended')), made timestamptz not null, until timestamptz not null, over timestamptz, why text, unique (opener, request));
create index common_due on till.common (until) where state = 'open';
-- everybody who takes part, and what he pays: fixed when it is opened
create table till.common_who (common uuid not null references till.common, account uuid not null references till.purse, no int not null, coins bigint not null check (coins > 0),
    again int not null default 0,                       -- so often he asked with a new number for what he had paid
    primary key (common, account), unique (common, no));
create index common_mine on till.common_who (account);
-- two steps: together with a column that has a default the whole table would be read for the reference
alter table till.spending add column common uuid references till.common;
alter table till.spending add column held bool not null default false;
alter table till.spending add constraint only_shares_wait check (not held or common is not null and ended is null) not valid;
-- TILL-21: also a common purchase that ended. Its number is that of his share
alter table till.waits drop constraint waits_why_check;
alter table till.waits add constraint waits_why_check check (why in ('gift', 'found', 'back', 'share')) not valid;
grant select, insert on till.common, till.common_who to till;
grant update (state, over, why) on till.common to till;
grant update (again) on till.common_who to till;
