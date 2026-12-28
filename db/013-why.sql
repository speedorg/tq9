-- why money went back, in the shop's own word (TILL-17)
alter table till.orders add column back_why text;
-- an order for which its owner cannot buy until a person has looked. One line for each word: a new word locks anew, the same word once more does not
create table till.locked (order_id bigint not null references till.orders, why text not null, at timestamptz not null, judged bool not null default false, primary key (order_id, why));
create index locked_open on till.locked (order_id) where not judged;
grant select, insert, update on till.locked to till;
