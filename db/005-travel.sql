-- Trips between communities of one owner (TRIP). We are the centre: which community has a character is decided here and nowhere else.
create schema travel;
-- one row: when a copy of ours was last at work, and on which database. Too long ago, or another database: every permission counts as given now (TRIP-10). shut: since then nobody travels, because the journal was lost
-- era: a new one whenever our own time was in doubt; no stamp of an older one counts (TRIP-7)
create table travel.centre (one bool primary key default true check (one), seen timestamptz, home text, shut timestamptz, era uuid not null default gen_random_uuid());
insert into travel.centre default values;
-- a community that took part in a trip. life: the name it gave itself, a new one each time it is put back from a copy; null: we have not heard one yet, or lost it. lives: how many we know of. given: last permission of this life, older: of all lives before
create table travel.world (
    community uuid primary key, life uuid, lives int not null default 1, given timestamptz, older timestamptz
);
-- lives that are over: none of them ever counts again
create table travel.life (community uuid not null, life uuid not null, primary key (community, life));
-- the answer to "what do you know of me", in parts of one moment. May be lost: then it is asked anew
create unlogged table travel.known (community uuid not null, revision uuid not null, part int not null, body bytea not null, made timestamptz not null, primary key (community, revision, part));
-- where a character is: home is its community, at where it stands. number only rises. since: the yes, then the last permission that named him. told: home has heard where he is
create table travel.person (
    home uuid not null, account uuid not null, at uuid not null, number bigint not null default 0 check (number >= 0), call uuid, since timestamptz, named bool not null default false,
    keep_until timestamptz, recalled bool not null default false, told bool not null default true, primary key (home, account), check (at = home or (call is not null and since is not null))
);
create index person_account on travel.person (account);
create index person_guest on travel.person (at) where at <> home;
create index person_since on travel.person (since) where at <> home;
create index person_untold on travel.person (home) where not told;
-- each call of a community, for ever: the same call hears the same answer (TRIP-2)
create table travel.call (
    by uuid not null, id uuid not null, kind text not null check (kind in ('leave', 'return')), target uuid, size int not null, state text not null check (state in ('open', 'yes', 'no')), why text, asked timestamptz not null,
    home_done bool not null default false, target_done bool not null default false, primary key (by, id)
);
create index call_open on travel.call (asked) where state = 'open';
create index call_home on travel.call (by) where not home_done;
create index call_target on travel.call (target) where not target_done;
-- why: the target does not let him in. Only he himself hears it
create table travel.call_person (by uuid not null, id uuid not null, home uuid not null, account uuid not null, number bigint not null, why text, primary key (by, id, home, account), foreign key (by, id) references travel.call);
create index call_person_account on travel.call_person (account);

-- the number a community knows somebody by, from the journal: his card itself may be younger than the copy that was put back
create table pass.kept (community uuid not null, account uuid not null, person uuid not null unique, primary key (community, account));
create index kept_account on pass.kept (account);
-- a community comes back from the journal before its owner has logged in again
alter table communities.community drop constraint community_owner_fkey;

grant usage on schema travel to door;
grant select, insert, update, delete on all tables in schema travel to door;
grant select, insert, update, delete on pass.kept to door;
