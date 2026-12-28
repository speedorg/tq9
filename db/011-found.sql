-- coins he found while playing (TILL-11): they are spent before a gift, and a gift before what he paid for (TILL-6)
alter table till.lot add column found bool not null default false, add check (not (found and bought));
