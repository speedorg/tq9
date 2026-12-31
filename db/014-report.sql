-- one moment of which the shop holds more than it shows (TILL-15)
alter table till.sales add column stuck timestamptz;
-- a reading since the last opening came to its end and found that hole: only then may a person sell all the same
alter table till.sales add column holed bool not null default false;
