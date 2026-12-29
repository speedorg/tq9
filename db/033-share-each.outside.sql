drop index concurrently if exists till.one_share_each;
create unique index concurrently one_share_each on till.spending (common, account) where common is not null and ended is null;
