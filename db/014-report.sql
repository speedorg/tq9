-- one moment of which the shop holds more than it shows (TILL-15)
alter table till.sales add column stuck timestamptz;
