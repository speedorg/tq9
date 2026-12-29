-- does the program of this city know the news "looks-changed"? The community first and then its news, as the door holds them
alter table communities.community add column knows_looks bool not null default false;
-- news that stands in no journal of ours: the till's journal brings it back
alter table communities.news alter column entry drop not null, add column taken bigint;
