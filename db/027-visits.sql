-- TILL-20: a day on which he got a pass. Told = the till has answered; the row goes three days after that
create table door.visit (account uuid not null, day date not null, coins bigint not null check (coins > 0), told bool not null default false, ask_at timestamptz not null, primary key (account, day));
create index visit_due on door.visit (ask_at) where not told;
create index visit_over on door.visit (ask_at);
grant select, insert, update, delete on door.visit to door;
