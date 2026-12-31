drop index concurrently if exists till.spending_sku;
create index concurrently spending_sku on till.spending (sku) where ended is null;
