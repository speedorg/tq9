-- coins he found while playing (TILL-6): they are spent before a gift, and a gift before what he paid for
alter table till.lot add column found bool not null default false, add constraint found_or_bought check (not (found and bought)) not valid;
