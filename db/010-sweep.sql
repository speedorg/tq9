-- what is over is found and removed in small batches, however large the tables are (DOOR-12)
create index token_over on door."OpenIddictTokens" ("ExpirationDate");
create index session_made on door."OpenIddictAuthorizations" ("CreationDate", "Id");
create index login_hash_free on door.login_hash (hash) where now_account is null;
create index gone_account_hash on door.gone_account (hash);
create index gone_account_over on door.gone_account (kept_until);
create index shut_by_over on door.shut_by (until);
create index challenge_over on door.used_challenge (until);
create index buying_over on door.buying (began);
