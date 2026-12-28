-- what a city says of itself besides (COMM-12)
alter table communities.alive add column set text, add column network int not null default 0, add column labels int not null default 0, add column by text, add column until bigint, add column state int not null default 1;
-- the last hourly word of each community (WORD). n only rises, over all its lives. entry: its line in the journal
create table travel.word (community uuid primary key, n bigint not null, life uuid not null, change bigint not null, sum text not null, at timestamptz not null, entry uuid not null);
grant select, insert, update, delete on travel.word to door;
-- a call of a life that is over, or of before a restore of ours: a city need not know it any more (WORD-4)
alter table travel.call add column old boolean not null default false;
