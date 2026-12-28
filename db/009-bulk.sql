-- orders to all communities, each signed with a second key that is not on our machines (BULK). A community that is made later gets them too
create table communities.bulk (id uuid primary key, kind text not null, what text not null, text text not null, made timestamptz not null);
-- news that are about no person: bulk is one of these, or a word about the community itself
alter table communities.news alter column person drop not null, add column bulk uuid references communities.bulk;
-- not in our list until then
alter table communities.community add column hidden timestamptz;
grant select, insert on communities.bulk to door;
