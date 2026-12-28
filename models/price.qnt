// The price of an order, while our table changes and a restore comes in between (TILL-16).
// One buyer, one order, three tables: the price is the number of the table. The order is played again from its line in the journal.
module price {
  const Fault: str
  type Row = { state: str, price: int }          // none, asked, paid, odd
  var table: int                                 // the price in force
  var known: int                                 // the table in our database: older than the one in force after a restore, until staff put it in again
  var saw: int                                   // what he saw last; 0 = nothing
  var yes: int                                   // the price he said yes to
  var order: Row
  var copy: { order: Row, known: int }
  var log: Row
  var shop: Row                                  // none, begun, charged
  var open: bool
  var times: int
  val None: Row = { state: "none", price: 0 }
  action init = all { table' = 1, known' = 1, saw' = 0, yes' = 0, order' = None, copy' = { order: None, known: 1 }, log' = None, shop' = None, open' = true, times' = 0 }
  action tables = all { table' = table, known' = known }
  action he = all { saw' = saw, yes' = yes }
  action still = all { copy' = copy, open' = open, times' = times }
  // what the order costs: it says so itself
  def costs(o) = if (Fault == "newTableOldOrder") known else o.price
  action newTable = all { open, table < 3, known == table, table' = table + 1, known' = table + 1, he, order' = order, log' = log, shop' = shop, still }
  action putInAgain = all { open, known < table, known' = table, table' = table, he, order' = order, log' = log, shop' = shop, still }
  // after a restore: the table we know is older than an order we made by a newer one, so it sells nothing
  def sells = Fault == "oldTableSells" or known >= order.price
  action look = all { open, sells, saw' = known, yes' = yes, tables, order' = order, log' = log, shop' = shop, still }
  action ask = all {
    open, order.state == "none", saw > 0, saw == known or Fault == "takesAnyPrice", yes' = saw, saw' = saw,
    order' = { state: "asked", price: known }, log' = { state: "asked", price: if (Fault == "priceNotLogged") 0 else known }, tables, shop' = shop, still,
  }
  action begin = all { open, order.state == "asked", shop.state == "none", shop' = { state: "begun", price: costs(order) }, tables, he, order' = order, log' = log, still }
  action charge = all { shop.state == "begun", shop' = { ...shop, state: "charged" }, tables, he, order' = order, log' = log, still }
  action hear = all {
    open, shop.state == "charged", order.state == "asked", val s = if (shop.price == costs(order)) "paid" else "odd"
    all { order' = { ...order, state: s }, log' = { ...log, state: s } }, tables, he, shop' = shop, still,
  }
  action backup = all { open, copy' = { order: order, known: known }, tables, he, order' = order, log' = log, shop' = shop, open' = open, times' = times }
  action putBack = all { times < 1, open' = false, times' = times + 1, order' = copy.order, known' = copy.known, table' = table, he, copy' = copy, log' = log, shop' = shop }
  action catchUp = all { not(open), open' = true, order' = if (log.state != "none" and log.price == 0) { ...log, price: known } else log, tables, he, copy' = copy, log' = log, shop' = shop, times' = times }
  action step = any { newTable, putInAgain, look, ask, begin, charge, hear, backup, putBack, catchUp }
  // the order costs what he said yes to, before and after every new table and every restore
  invariant KeepsItsPrice = open and order.state != "none" implies costs(order) == yes
  // and the shop takes no other sum from him, so its word always fits
  invariant TakesWhatHeSaw = shop.state != "none" implies shop.price == yes
  invariant NothingOdd = order.state != "odd"
  // nobody is shown a price from a table that one we sold by has replaced
  invariant NoOldTable = open and saw > 0 and order.state != "none" and times == 1 implies saw >= order.price
  observation paidAtTheOldPrice = order.state == "paid" and order.price == 1 and known == 3
  observation paidAfterARestore = open and times == 1 and order.state == "paid" and order.price == 2 and known == 1
}
module none { import price(Fault = "none").* }
module newTableOldOrder { import price(Fault = "newTableOldOrder").* }
module takesAnyPrice { import price(Fault = "takesAnyPrice").* }
module priceNotLogged { import price(Fault = "priceNotLogged").* }
module oldTableSells { import price(Fault = "oldTableSells").* }
