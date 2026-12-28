-- A second player at one PC, with a code and without a login there (SEAT)
create schema seats;
-- a code on a screen, for some minutes. id: the secret with which the PC fetches the pass. who, num, made: since somebody has confirmed; entry: the line in the journal that gives him his number there, if he had none. May be lost: then a new code is shown
create unlogged table seats.code (
    id uuid primary key, code text not null unique, by uuid not null, community uuid not null, player_key text not null, pc text not null, life text not null, until timestamptz not null,
    who uuid, num bigint, made timestamptz, entry uuid, check ((who is null) = (num is null) and (who is null) = (made is null))
);
create index code_by on seats.code (by);
create index code_who on seats.code (who);
create index code_until on seats.code (until);
-- wrong codes, each with its time
create unlogged table seats.wrong (account uuid not null, at timestamptz not null);
create index wrong_account on seats.wrong (account, at);
-- the newest number of each person's seat passes: only rises. After a restore our new life stands in its upper half
create table seats.number (account uuid primary key, num bigint not null);

grant usage on schema seats to door;
grant select, insert, update, delete on all tables in schema seats to door;
