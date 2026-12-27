-- did anybody ever have a purse at the till? A door that was not told where the till is asks this before it deletes somebody (DEL-6). One yes or no: of the till itself the door still sees nothing
create function door.till_used() returns bool language sql stable security definer set search_path = pg_catalog as 'select exists (select from till.purse)';
revoke all on function door.till_used() from public;
grant execute on function door.till_used() to door;
