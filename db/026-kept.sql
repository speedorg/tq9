-- TILL-20: the door has the line that keeps his number. In no journal: a till that forgets it is told once more, and never gives too early
alter table till.purse add column kept bool not null default false;
grant update (kept) on till.purse to till;
