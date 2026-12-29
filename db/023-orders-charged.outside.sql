drop index concurrently if exists till.orders_charged;
create index concurrently orders_charged on till.orders (charged_at) where charged_at is not null;
