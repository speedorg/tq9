drop index concurrently if exists till.orders_price;
create index concurrently orders_price on till.orders (price_no) where price_no is not null;
