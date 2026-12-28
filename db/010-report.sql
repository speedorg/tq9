-- one moment of which the shop holds more than it shows: after a restore nothing is sold until that is settled or a person opens (TILL-15)
alter table till.sales add column stuck timestamptz;
