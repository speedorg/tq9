-- TILL-22: shown and for sale are two switches. A thing may be shown without a price, but then it is not for sale
alter table till.thing add column shown bool not null default true, alter column coins drop not null, add constraint priced check (coins is not null or not for_sale),
    add constraint hidden check (shown or not for_sale);
