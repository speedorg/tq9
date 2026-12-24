-- What the program itself may do. It cannot change the form of the database and cannot change or delete the journal (SHELL-9).
grant usage on schema shell, door, communities, pass, bans to door;
grant select, insert, update, delete on all tables in schema door, communities, bans to door;
grant select, insert, update, delete on pass.card, pass.player_key to door;
grant select, update (withdrawn_at) on pass.key to door;
grant select, update on shell.gate to door;
grant select, insert, update (written) on shell.journal to door;
grant usage on all sequences in schema shell, door to door;
