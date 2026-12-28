// The limit of a purse, an order that is charged after we had given it up, and the coins of a day in a city, with a restore in between (TILL-11, 20).
// One purse with room for 2. Three orders of 1 and two days of 1. What is told and what is written is one step here; that both come in this order is proven in restore.qnt.
module limit {
  const Fault: str
  type Lot = { state: str, held: bool, wish: bool }       // none, asked, failed (given up), paid, back
  type Db = { lots: int -> Lot, days: int -> int }        // days: how many lots this day has brought
  type Log = { asked: Set[int], failed: Set[int], paid: Set[int], wish: Set[int], held: Set[int], back: Set[int], days: Set[int] }
  var db: Db
  var copy: Db
  var log: Log
  var shop: int -> str                                    // none, charged, back
  var seen: { sent: Set[int], days: Set[int] }            // wishes that were ever written; days he was told
  var open: bool
  var times: int
  val Orders = Set(1, 2, 3)
  val Days = Set(1, 2)
  val Room = 2
  val New: Lot = { state: "none", held: false, wish: false }
  val Empty: Db = { lots: Orders.mapBy(_ => New), days: Days.mapBy(_ => 0) }
  action init = all {
    db' = Empty, copy' = Empty, log' = { asked: Set(), failed: Set(), paid: Set(), wish: Set(), held: Set(), back: Set(), days: Set() },
    shop' = Orders.mapBy(_ => "none"), seen' = { sent: Set(), days: Set() }, open' = true, times' = 0,
  }
  action still = all { copy' = copy, open' = open, times' = times }
  def st(o) = db.lots.get(o).state
  def lay(o, l) = { ...db, lots: db.lots.set(o, l) }
  def days = db.days.get(1) + db.days.get(2)
  // what is his: found, free, frozen, and what is under way
  def has = days + Orders.filter(o => st(o) == "asked" or st(o) == "paid" and not(Fault == "heldNotCounted" and db.lots.get(o).held)).size()
  action ask(o) = all { open, st(o) == "none", has < Room, db' = lay(o, { ...New, state: "asked" }), log' = { ...log, asked: log.asked.union(Set(o)) }, shop' = shop, seen' = seen, still }
  // the shop said no, or a day is over: it leaves room for others, and that lies in the journal
  action giveUp(o) = all { open, st(o) == "asked", db' = lay(o, { ...New, state: "failed" }), log' = if (Fault == "failNotLogged") log else { ...log, failed: log.failed.union(Set(o)) }, shop' = shop, seen' = seen, still }
  action charge(o) = all { shop.get(o) == "none", o.in(log.asked), shop' = shop.set(o, "charged"), db' = db, log' = log, seen' = seen, still }
  // he has paid, so it is his. Is there no room for it any more, it is frozen and the wish stands in the same line of the journal
  action hear(o) = all {
    open, shop.get(o) == "charged", st(o).in(Set("asked", "failed")),
    val late = st(o) == "failed" and has >= Room and Fault != "lateOverTheLimit"
    all {
      db' = lay(o, { state: "paid", held: late, wish: late }), seen' = if (late) { ...seen, sent: seen.sent.union(Set(o)) } else seen,
      log' = { ...log, paid: log.paid.union(Set(o)), wish: if (late and Fault != "wishNotInTheLine") log.wish.union(Set(o)) else log.wish },
    }, shop' = shop, still,
  }
  action freeze(o) = all { open, st(o) == "paid", not(db.lots.get(o).held), db' = lay(o, { ...db.lots.get(o), held: true }), log' = { ...log, held: log.held.union(Set(o)) }, shop' = shop, seen' = seen, still }
  action payBack(o) = all { open, db.lots.get(o).wish, shop.get(o) == "charged", shop' = shop.set(o, "back"), db' = db, log' = log, seen' = seen, still }
  action hearBack(o) = all { open, shop.get(o) == "back", st(o) != "back", db' = lay(o, { ...New, state: "back" }), log' = { ...log, back: log.back.union(Set(o)) }, shop' = shop, seen' = seen, still }
  // the door tells a day as often as it likes
  action found(d) = all {
    open, db.days.get(d) == 0 or Fault == "dayCountsTwice" and db.days.get(d) < 2, has < Room or Fault == "foundOverTheLimit",
    db' = { ...db, days: db.days.set(d, db.days.get(d) + 1) }, log' = if (Fault == "dayNotLogged") log else { ...log, days: log.days.union(Set(d)) }, shop' = shop, seen' = { ...seen, days: seen.days.union(Set(d)) }, still,
  }
  action backup = all { open, copy' = db, db' = db, log' = log, shop' = shop, seen' = seen, open' = open, times' = times }
  action putBack = all { times < 1, db' = copy, open' = false, times' = times + 1, copy' = copy, log' = log, shop' = shop, seen' = seen }
  action catchUp = all {
    not(open), open' = true, times' = times, copy' = copy, log' = log, shop' = shop, seen' = seen,
    db' = { days: Days.mapBy(d => if (d.in(log.days)) 1 else db.days.get(d)), lots: Orders.mapBy(o =>
      if (o.in(log.back)) { ...New, state: "back" } else if (o.in(log.paid)) { state: "paid", held: o.in(log.held) or o.in(log.wish), wish: o.in(log.wish) }
      else if (o.in(log.asked)) { ...New, state: if (st(o) == "failed" or o.in(log.failed)) "failed" else "asked" } else db.lots.get(o)) },
  }
  action step = any { backup, putBack, catchUp, { nondet o = Orders.oneOf() any { ask(o), giveUp(o), charge(o), hear(o), freeze(o), payBack(o), hearBack(o) } }, { nondet d = Days.oneOf() found(d) } }
  // whatever he has and nobody gives back fits
  invariant NotOver = open implies days + Orders.filter(o => (st(o) == "paid" or st(o) == "asked") and not(db.lots.get(o).wish)).size() <= Room
  invariant WishStays = open implies seen.sent.forall(o => st(o) == "paid" and db.lots.get(o).wish or st(o) == "back")
  // money for nothing is never forgotten
  invariant NobodyPaysForNothing = open implies Orders.forall(o => shop.get(o) == "charged" implies st(o).in(Set("asked", "failed", "paid")))
  invariant DayOnce = Days.forall(d => db.days.get(d) <= 1)
  invariant DayStays = open implies seen.days.forall(d => db.days.get(d) >= 1)
  observation lateWentBack = open and times == 1 and Orders.exists(o => o.in(seen.sent) and st(o) == "back")
  observation lateFitted = Orders.exists(o => st(o) == "paid" and not(o.in(seen.sent))) and days == 1 and times == 1
}
module none { import limit(Fault = "none").* }
module lateOverTheLimit { import limit(Fault = "lateOverTheLimit").* }
module heldNotCounted { import limit(Fault = "heldNotCounted").* }
module failNotLogged { import limit(Fault = "failNotLogged").* }
module wishNotInTheLine { import limit(Fault = "wishNotInTheLine").* }
module foundOverTheLimit { import limit(Fault = "foundOverTheLimit").* }
module dayCountsTwice { import limit(Fault = "dayCountsTwice").* }
module dayNotLogged { import limit(Fault = "dayNotLogged").* }
