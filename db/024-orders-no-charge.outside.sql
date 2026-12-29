drop index concurrently if exists till.orders_no_charge;
create index concurrently orders_no_charge on till.orders (id) where charged_at is null and state in ('paid', 'back');
