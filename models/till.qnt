// Buying, spending, giving back, the shop taking back, and a restore in between. Lines TILL-1 to 12.
// One buyer. Two orders of 2 coins (1, 2) and one gift of 2 coins (0). Thing 1 costs 3, so it always hangs on both; thing 2 costs 1.
// Database and second log change in one step here: that the word goes out only after both is proven in restore.qnt.
module till {
  const Fault: str
  // at us, for each order: none, asked (written, the shop may know it), paid, back
  type Lot = { state: str, left: int, wish: bool }
  type Spent = { thing: int, from: int -> int }
  type Db = { lots: int -> Lot, spent: Set[Spent], had: Set[int] }      // had: requests for a thing that were carried out, also when it ended since
  // the second log, at another place. It only grows
  type Log = { asked: Set[int], paid: Set[int], spent: Set[Spent], wish: Set[int], denied: Set[int], back: Set[int], gift: bool }
  // what he was told: these coins are yours, this thing is yours, this thing ended, we give it back
  type Told = { paid: Set[int], thing: Set[int], ended: Set[int], wish: Set[int], late: bool, gift: bool, early: bool }       // early: a bought coin went while a gift was left

  var db: Db
  var copy: Db
  var log: Log
  var shop: int -> str                     // what is true there: none, begun, charged, back
  var refunds: int                         // how often the shop paid money back
  var road2: Set[int]                      // paid back outside the shop
  var told: Told
  var open: bool
  var times: int
  val Orders = Set(1, 2)
  val Lots = Set(0, 1, 2)
  val Things = Set(1, 2)
  val Size = 2
  def price(t) = if (t == 1) 3 else 1
  val New: Lot = { state: "none", left: 0, wish: false }
  val Empty: Db = { lots: Lots.mapBy(_ => New), spent: Set(), had: Set() }
  action init = all {
    db' = Empty, copy' = Empty, log' = { asked: Set(), paid: Set(), spent: Set(), wish: Set(), denied: Set(), back: Set(), gift: false },
    shop' = Orders.mapBy(_ => "none"), refunds' = 0, road2' = Set(), open' = true, times' = 0,
    told' = { paid: Set(), thing: Set(), ended: Set(), wish: Set(), late: false, gift: false, early: false },
  }
  def lay(d, o, l) = { ...d, lots: d.lots.set(o, l) }
  def st(o) = db.lots.get(o).state
  action still = all { copy' = copy, open' = open, times' = times }
  action quiet = all { shop' = shop, refunds' = refunds, road2' = road2 }

  // 1. first our row and the second log, then the call
  action ask(o) = all {
    open, st(o) == "none", db' = lay(db, o, { ...New, state: "asked" }),
    log' = if (Fault == "orderNotLogged") log else { ...log, asked: log.asked.union(Set(o)) }, told' = told, quiet, still,
  }
  // the answers of the shop may be lost: these steps change nothing at us
  action begin(o) = all { open, st(o) == "asked", shop.get(o) == "none", shop' = shop.set(o, "begun"), db' = db, log' = log, told' = told, refunds' = refunds, road2' = road2, still }
  action charge(o) = all { shop.get(o) == "begun", shop' = shop.set(o, "charged"), db' = db, log' = log, told' = told, refunds' = refunds, road2' = road2, still }
  // "charged": in its answer, when we ask, or in its report. It can come twice
  action hear(o) = all {
    open, shop.get(o) == "charged", st(o) == "asked" or Fault == "countsTwice" and st(o) == "paid",
    db' = lay(db, o, { ...db.lots.get(o), state: "paid", left: db.lots.get(o).left + Size }),
    log' = if (Fault == "yesBeforeLog") log else { ...log, paid: log.paid.union(Set(o)) },
    told' = { ...told, paid: told.paid.union(Set(o)) }, quiet, still,
  }
  action give = all {
    open, not(db.lots.get(0).state == "paid"), not(log.gift), db' = lay(db, 0, { state: "paid", left: Size, wish: false }),
    log' = if (Fault == "giftNotLogged") log else { ...log, gift: true }, told' = { ...told, gift: true }, quiet, still,
  }
  // 2. a thing for coins: the gift first, then the oldest order
  def free(o) = if (st(o) == "paid" and (not(db.lots.get(o).wish) or Fault == "spendsFrozen")) db.lots.get(o).left else 0
  action spend(t) = all {
    open, not(t.in(db.had)), free(0) + free(1) + free(2) >= price(t),
    def least(x, y) = if (x < y) x else y
    val g = if (Fault == "oldestFirst") least(free(0), price(t) - least(free(1) + free(2), price(t))) else least(free(0), price(t))
    val a = least(free(1), price(t) - g)
    val s = { thing: t, from: Map(0 -> g, 1 -> a, 2 -> price(t) - g - a) }
    all {
      db' = { spent: db.spent.union(Set(s)), had: db.had.union(Set(t)), lots: Lots.mapBy(o => { ...db.lots.get(o), left: db.lots.get(o).left - s.from.get(o) }) },
      log' = if (Fault == "spendNotLogged") log else { ...log, spent: log.spent.union(Set(s)) },
      told' = { ...told, thing: told.thing.union(Set(t)), late: told.late or Orders.exists(o => s.from.get(o) > 0 and db.lots.get(o).wish), early: told.early or g < free(0) and g < price(t) },
    }, quiet, still,
  }
  // 3. give back: freeze and write the wish, then call. Silence: ask again, on the same road
  action wish(o) = all {
    open, st(o) == "paid", not(db.lots.get(o).wish), not(o.in(log.denied)), db' = lay(db, o, { ...db.lots.get(o), wish: true }),
    log' = if (Fault == "wishNotLogged") log else { ...log, wish: log.wish.union(Set(o)) }, told' = { ...told, wish: told.wish.union(Set(o)) }, quiet, still,
  }
  // the answer may be lost, then the same call comes again. Assumed of the shop: under the number of the order it pays back once
  action call(o) = all { open, db.lots.get(o).wish, shop.get(o).in(Set("charged", "back")), refunds < 4, shop' = shop.set(o, "back"),
    refunds' = if (shop.get(o) == "charged" or Fault == "newNumber") refunds + 1 else refunds, db' = db, log' = log, told' = told, road2' = road2, still }
  action otherRoad(o) = all { Fault == "secondRoad", open, db.lots.get(o).wish, not(o.in(road2)), road2' = road2.union(Set(o)), db' = db, log' = log, shop' = shop, refunds' = refunds, told' = told, still }
  // the shop says no, for good: the coins are free again
  action deny(o) = all {
    open, db.lots.get(o).wish, shop.get(o) == "charged", db' = lay(db, o, { ...db.lots.get(o), wish: false }),
    log' = { ...log, denied: log.denied.union(Set(o)) }, told' = { ...told, wish: told.wish.exclude(Set(o)) }, quiet, still,
  }
  // the bank, or the shop by itself, also while a wish runs
  action chargeback(o) = all { shop.get(o) == "charged", shop' = shop.set(o, "back"), refunds' = refunds + 1, db' = db, log' = log, told' = told, road2' = road2, still }
  // the rest of the lot goes, what it helped to buy ends, other lots get back their part
  def undo(d, o) = {
    val hit = d.spent.filter(s => s.from.get(o) > 0)
    { spent: d.spent.exclude(hit), had: d.had, lots: Lots.mapBy(p => {
        val l = d.lots.get(p)
        if (p == o) { ...l, state: "back", left: 0, wish: false }
        else if (l.state != "paid" or Fault == "othersLose") l
        else { ...l, left: l.left + hit.fold(0, (n, s) => n + s.from.get(p)) } }) }
  }
  action hearBack(o) = all {
    open, shop.get(o) == "back", st(o).in(Set("asked", "paid")),
    val d = if (Fault == "keepsTheThing") lay(db, o, { state: "back", left: 0, wish: false }) else undo(db, o)
    all { db' = d, told' = { ...told, ended: told.ended.union(db.spent.exclude(d.spent).map(s => s.thing)) } },
    log' = if (Fault == "backNotLogged") log else { ...log, back: log.back.union(Set(o)) }, quiet, still,
  }
  // 4. the restore: shut until the log is played on top
  action backup = all { open, copy' = db, db' = db, log' = log, told' = told, quiet, open' = open, times' = times }
  action putBack = all { times < 1, db' = copy, open' = (Fault == "opensAtOnce"), times' = times + 1, copy' = copy, log' = log, told' = told, quiet }
  action catchUp = all {
    not(open), open' = true,
    // worked out from the log alone
    val base = Lots.mapBy(o =>
      if (o == 0) { if (log.gift) { state: "paid", left: Size - log.spent.fold(0, (n, s) => n + s.from.get(0)), wish: false } else db.lots.get(0) }
      else if (o.in(log.paid)) { state: "paid", left: Size - log.spent.fold(0, (n, s) => n + s.from.get(o)), wish: o.in(log.wish) and not(o.in(log.denied)) }
      else if (o.in(log.asked)) { ...New, state: "asked" } else db.lots.get(o))
    val all1 = log.back.fold({ lots: base, spent: log.spent, had: log.spent.map(s => s.thing) }, (e, o) => undo(e, o))
    db' = if (Fault == "forgetsRequests") { ...all1, had: all1.spent.map(s => s.thing) } else all1,
    copy' = copy, times' = times, log' = log, told' = told, quiet,
  }
  action step = any {
    backup, putBack, catchUp, give,
    { nondet o = Orders.oneOf() any { ask(o), begin(o), charge(o), hear(o), wish(o), call(o), otherRoad(o), deny(o), chargeback(o), hearBack(o) } },
    { nondet t = Things.oneOf() spend(t) },
  }
  def used(o) = db.spent.fold(0, (n, s) => n + s.from.get(o))
  // every coin of a paid lot is free or lies in a thing that lives
  invariant LotsAreWhole = open implies Lots.forall(o => and {
    db.lots.get(o).left >= 0, st(o) == "paid" implies db.lots.get(o).left + used(o) == Size, st(o) != "paid" implies db.lots.get(o).left == 0 })
  // no thing lives that hangs on money that went back
  invariant NothingForNothing = open implies db.spent.forall(s => Lots.forall(o => s.from.get(o) > 0 implies st(o) == "paid"))
  // what he was told stays true
  invariant PaidStays = open implies told.paid.forall(o => st(o).in(Set("paid", "back"))) and (told.gift implies st(0) == "paid")
  // what he paid money for goes last, so it stays refundable longest
  invariant BoughtLast = not(told.early)
  invariant ThingStays = open implies told.thing.exclude(told.ended).forall(t => db.spent.exists(s => s.thing == t))
  invariant EndedStays = open implies told.ended.forall(t => db.spent.forall(s => s.thing != t))
  invariant WishStays = open implies told.wish.forall(o => db.lots.get(o).wish or st(o) == "back")
  invariant FrozenIsFrozen = not(told.late)
  invariant OnePayBack = refunds <= Orders.filter(o => shop.get(o) == "back").size() and road2.forall(o => shop.get(o) != "back")
  // he paid and has nothing: then we still know the order, and ask for it
  invariant NobodyPaysForNothing = open implies Orders.forall(o => shop.get(o) == "charged" implies st(o).in(Set("asked", "paid")))
  observation twoLots = db.spent.exists(s => s.from.get(1) > 0 and s.from.get(2) > 0)
  observation partCameBack = told.ended.contains(1) and st(2) == "paid" and db.lots.get(2).left == Size
  observation boughtAgain = told.ended.contains(1) and db.spent.exists(s => s.thing == 2) and times == 1 and open
  observation wishWaits = times == 1 and open and Orders.exists(o => db.lots.get(o).wish and shop.get(o) == "charged")
  observation paidUnknown = times == 1 and open and Orders.exists(o => shop.get(o) == "charged" and st(o) == "asked")
}
module none { import till(Fault = "none").* }
module orderNotLogged { import till(Fault = "orderNotLogged").* }
module countsTwice { import till(Fault = "countsTwice").* }
module yesBeforeLog { import till(Fault = "yesBeforeLog").* }
module spendsFrozen { import till(Fault = "spendsFrozen").* }
module spendNotLogged { import till(Fault = "spendNotLogged").* }
module wishNotLogged { import till(Fault = "wishNotLogged").* }
module secondRoad { import till(Fault = "secondRoad").* }
module othersLose { import till(Fault = "othersLose").* }
module keepsTheThing { import till(Fault = "keepsTheThing").* }
module backNotLogged { import till(Fault = "backNotLogged").* }
module opensAtOnce { import till(Fault = "opensAtOnce").* }
module newNumber { import till(Fault = "newNumber").* }
module oldestFirst { import till(Fault = "oldestFirst").* }
module giftNotLogged { import till(Fault = "giftNotLogged").* }
module forgetsRequests { import till(Fault = "forgetsRequests").* }
