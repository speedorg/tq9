// Several people pay one thing together (SHARE-2 to 5, 7): one puts coins in, one takes his out, the time runs out, a lot is frozen or paid back, all at once, in two copies of the program that may die at any moment.
// Each has one lot of 2 coins and every share is 1. Two purchases overlap. A copy holds purses one after the other, looks, and writes everything in one act; dying lets go of the purses and leaves nothing half done.
// That the journal tells the same in the same order is proven in restore.qnt: there is one line for each act.
module share {
  const Fault: str
  type Work = { act: str, who: int, c: str, held: Set[int], need: Set[int], saw: Set[int], sawState: str }
  var st: str -> str                       // open, whole, void (never came to be), ended (paid back)
  var paid: str -> Set[int]                // whose coins lie in it
  var free: int -> int
  var lot: int -> str                      // good, frozen, gone
  var made: str -> int                     // how often it became whole
  var work: int -> Work
  var bare: bool                           // an act changed a purse that it did not hold
  val People = Set(1, 2, 3)
  val Commons = Set("a", "b")
  val Copies = Set(1, 2)
  def named(c) = if (c == "a") People else Set(1, 2)
  val Idle: Work = { act: "", who: 0, c: "a", held: Set(), need: Set(), saw: Set(), sawState: "" }
  // the opener's own coins go in with the opening
  action init = all {
    st' = Commons.mapBy(_ => "open"), paid' = Commons.mapBy(_ => Set(1)), free' = Map(1 -> 0, 2 -> 2, 3 -> 2), lot' = People.mapBy(_ => "good"),
    made' = Commons.mapBy(_ => 0), work' = Copies.mapBy(_ => Idle), bare' = false,
  }
  action books = all { st' = st, paid' = paid, free' = free, lot' = lot, made' = made, bare' = bare }
  // whoever makes or ends a whole one holds the purses of all; for his own coins in an open one his own purse is enough, because it cannot become whole without it
  def touched(p) = Set(p).union(Commons.filter(c => st.get(c) == "whole" and p.in(paid.get(c))).map(c => named(c)).flatten())
  def needs(act, p, c) = if (act == "leave" or act == "freeze" or Fault == "twoLastShares" and act == "join") Set(p) else if (act == "back") touched(p) else named(c)
  val looksEarly = Fault.in(Set("twoLastShares", "leaveSawOpen", "backTwice"))
  action begin(w, act, p, c) = all {
    work.get(w).act == "", p.in(named(c)), act.in(Set("leave", "join", "close")) implies st.get(c) == "open", act.in(Set("freeze", "thaw", "back")) implies c == "a", lot.get(p) != "gone", act == "close" implies p == 1,
    work' = work.set(w, { act: act, who: p, c: c, held: Set(), need: needs(act, p, c), saw: if (looksEarly) paid.get(c) else Set(), sawState: if (looksEarly) st.get(c) else "" }), books,
  }
  def rest(w) = work.get(w).need.exclude(work.get(w).held)
  def coming(w) = if (Fault == "anyOrder" and work.get(w).who.in(rest(w))) Set(work.get(w).who) else rest(w).filter(p => rest(w).forall(q => p <= q))
  def taken(w) = Copies.exclude(Set(w)).map(v => work.get(v).held).flatten()
  action take(w) = all { work.get(w).act != "", rest(w) != Set(), coming(w).intersect(taken(w)) == Set(), work' = work.set(w, { ...work.get(w), held: work.get(w).held.union(coming(w)) }), books }
  action dies(w) = all { work.get(w).act != "", work' = work.set(w, Idle), books }
  // ---- what an act writes, once it holds what it needs. "saw" is what it had read before that: only a mistake looks there
  def judged(w, c) = if (Fault.in(Set("backTwice", "leaveSawOpen"))) work.get(w).sawState else st.get(c)
  action nothing = books
  action join(w, p, c) =
    val inIt = (if (Fault == "twoLastShares") work.get(w).saw else paid.get(c)).union(Set(p))
    val full = inIt == named(c)
    if (st.get(c) == "open" and not(p.in(paid.get(c))) and free.get(p) > 0 and (lot.get(p) == "good" or Fault == "frozenJoins")) all {
      paid' = paid.set(c, paid.get(c).union(Set(p))), free' = free.setBy(p, n => n - 1), st' = if (full) st.set(c, "whole") else st, made' = if (full) made.setBy(c, n => n + 1) else made,
      lot' = lot, bare' = (bare or full and not(named(c).subseteq(work.get(w).held))),
    } else nothing
  action leave(w, p, c) =
    if (judged(w, c) == "open" and p.in(paid.get(c))) all { paid' = paid.set(c, paid.get(c).exclude(Set(p))), free' = free.setBy(p, n => n + 1), st' = st, lot' = lot, made' = made, bare' = bare } else nothing
  // closed by its opener, or its time is up: both copies may come to it
  action close(w, c) =
    val who = if (Fault == "backTwice") work.get(w).saw else paid.get(c)
    val given = if (Fault == "voidForgetsOne") who.exclude(Set(2)) else who
    if (judged(w, c) == "open") all { st' = st.set(c, "void"), paid' = paid.set(c, Set()), free' = People.mapBy(p => free.get(p) + if (p.in(given)) 1 else 0), lot' = lot, made' = made, bare' = (bare or not(who.subseteq(work.get(w).held))) } else nothing
  def open(p) = Commons.filter(c => st.get(c) == "open" and p.in(paid.get(c)))
  action freeze(p) =
    if (lot.get(p) == "good") all { lot' = lot.set(p, "frozen"), paid' = Commons.mapBy(c => if (c.in(open(p))) paid.get(c).exclude(Set(p)) else paid.get(c)), free' = free.setBy(p, n => n + open(p).size()), st' = st, made' = made, bare' = bare } else nothing
  action thaw(p) = if (lot.get(p) == "frozen") all { lot' = lot.set(p, "good"), paid' = paid, free' = free, st' = st, made' = made, bare' = bare } else nothing
  action back(w, p) =
    val ends = if (Fault == "thingStays") Set() else Commons.filter(c => st.get(c) == "whole" and p.in(paid.get(c)))
    if (lot.get(p) != "gone") all {
      lot' = lot.set(p, "gone"), st' = Commons.mapBy(c => if (c.in(ends)) "ended" else st.get(c)), made' = made,
      paid' = Commons.mapBy(c => if (c.in(ends)) Set() else paid.get(c).exclude(if (st.get(c) == "open") Set(p) else Set())),
      free' = People.mapBy(q => if (q == p) 0 else free.get(q) + ends.filter(c => q.in(paid.get(c))).size()),
      bare' = (bare or not(ends.map(c => named(c)).flatten().subseteq(work.get(w).held))),
    } else nothing
  action write(w) = {
    val x = work.get(w)
    all {
      x.act != "", rest(w) == Set(),
      // more hangs on this lot than when he looked: let go of all and hold them anew in order
      if (x.act == "back" and Fault != "doesNotLookAgain" and not(touched(x.who).subseteq(x.held))) all { work' = work.set(w, { ...x, held: Set(), need: touched(x.who) }), books }
      else all { work' = work.set(w, Idle), any {
        all { x.act == "join", join(w, x.who, x.c) }, all { x.act == "leave", leave(w, x.who, x.c) }, all { x.act == "close", close(w, x.c) },
        all { x.act == "freeze", freeze(x.who) }, all { x.act == "thaw", thaw(x.who) }, all { x.act == "back", back(w, x.who) } } },
    }
  }
  action step = {
    nondet w = Copies.oneOf()
    any { take(w), dies(w), write(w), { nondet act = Set("join", "leave", "close", "freeze", "thaw", "back").oneOf() nondet p = People.oneOf() nondet c = Commons.oneOf() begin(w, act, p, c) } }
  }
  def lies(p) = Commons.filter(c => p.in(paid.get(c))).size()
  // no coin lost, none doubled
  invariant CoinsStay = People.forall(p => if (lot.get(p) == "gone") free.get(p) == 0 else free.get(p) + lies(p) == 2)
  invariant WholeIsExact = Commons.forall(c => and { st.get(c) == "whole" iff paid.get(c) == named(c), made.get(c) <= 1, st.get(c) == "ended" implies made.get(c) == 1 })
  invariant NothingStaysHeld = Commons.forall(c => st.get(c).in(Set("void", "ended")) implies paid.get(c) == Set())
  invariant NothingForNothing = Commons.forall(c => paid.get(c).forall(p => lot.get(p) != "gone" and (st.get(c) == "open" implies lot.get(p) == "good")))
  invariant OnlyWhatItHolds = not(bare)
  invariant NoCircle = not(Copies.forall(w => work.get(w).act != "" and rest(w) != Set() and coming(w).intersect(taken(w)) != Set()))
  observation bothWhole = Commons.forall(c => st.get(c) == "whole")
  observation oneEndsOneVoid = st.get("a") == "ended" and st.get("b") == "void"
  observation leftAndWhole = st.get("b") == "whole" and paid.get("a") == Set()
}
module none { import share(Fault = "none").* }
module twoLastShares { import share(Fault = "twoLastShares").* }
module leaveSawOpen { import share(Fault = "leaveSawOpen").* }
module voidForgetsOne { import share(Fault = "voidForgetsOne").* }
module backTwice { import share(Fault = "backTwice").* }
module thingStays { import share(Fault = "thingStays").* }
module frozenJoins { import share(Fault = "frozenJoins").* }
module doesNotLookAgain { import share(Fault = "doesNotLookAgain").* }
module anyOrder { import share(Fault = "anyOrder").* }
