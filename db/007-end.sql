-- our end (END): since then no permission for a trip is given and nobody leaves, for good. last: the last one before
alter table travel.centre add column ended timestamptz, add column last timestamptz;
