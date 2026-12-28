// What the till takes back reaches every city (OUT-1 2 3 4 6). Kim and Lee each own one thing; it can be taken back, a new one bought, the books put back once.
module out {
  const Fault: str
  type Thing = { who: str, id: int }
  type Change = { n: int, who: str, id: int, looks: int, due: bool }           // due: its journal line is not written yet
  type Db = { has: Set[Thing], back: Set[Thing], changes: Set[Change], last: int, first: int, life: int, mark: int, news: Set[Change] }
  type Paper = { who: str, looks: int, ids: Set[int], back: Set[Thing], life: int }     // back is a ghost: what had been taken when the things were read

  var db: Db
  var copy: Db
  var journal: Set[Thing]
  var slow: Set[Change]                     // numbered, not committed; only when the counter is not held until the end
  var half: Set[{ who: str, looks: int }]   // the number was read, the things were not
  var papers: Set[Paper]
  var low: str -> int                       // what the city keeps
  var got: Set[Change]                      // news the city has read
  var made: int
  var time: int
  var restored: bool
  val People = Set("kim", "lee")
  val Fresh: Db = { has: Set({ who: "kim", id: 1 }, { who: "lee", id: 2 }), back: Set(), changes: Set(), last: 0, first: 0, life: 0, mark: 0, news: Set() }
  action init = all {
    db' = Fresh, copy' = Fresh, journal' = Set(), slow' = Set(), half' = Set(), papers' = Set(), low' = People.mapBy(_ => 0), got' = Set(), made' = 2, time' = 0, restored' = false,
  }
  def max(a, b) = if (a > b) a else b
  def looksOf(d, who) = d.changes.filter(c => c.who == who).fold(d.first, (m, c) => max(m, c.looks))
  def change(d, x, due) = { n: d.last + 1, who: x.who, id: x.id, looks: looksOf(d, x.who) + 1, due: due }
  def gone(d, x) = { ...d, has: d.has.exclude(Set(x)), back: d.back.union(Set(x)) }
  def take(d, x, due) = { ...gone(d, x), changes: d.changes.union(Set(change(d, x, due))), last: d.last + 1 }
  def owned(d, who) = d.has.filter(x => x.who == who).map(x => x.id)

  // OUT-1: one act. Lee may be paid back while Kim's act is still open, unless the counter is held
  action payBack(x) = all {
    x.in(db.has), not(slow.exists(c => c.who == x.who)),
    any {
      all { Fault != "counterBeforeCommit", db' = take(db, x, true), slow' = slow },
      all { Fault == "counterBeforeCommit", slow' = slow.union(Set(change(db, x, true))), db' = { ...db, last: db.last + 1 } },
      all { Fault == "afterTheCommit", db' = gone(db, x), slow' = slow },
    },
    copy' = copy, journal' = journal, half' = half, papers' = papers, low' = low, got' = got, made' = made, time' = time, restored' = restored,
  }
  action commit(c) = all {
    db' = { ...gone(db, { who: c.who, id: c.id }), changes: db.changes.union(Set(c)) }, slow' = slow.exclude(Set(c)),
    copy' = copy, journal' = journal, half' = half, papers' = papers, low' = low, got' = got, made' = made, time' = time, restored' = restored,
  }
  action buy = all {
    made < 3, not(db.has.exists(x => x.who == "kim")), db' = { ...db, has: db.has.union(Set({ who: "kim", id: made + 1 })) }, made' = made + 1,
    copy' = copy, journal' = journal, slow' = slow, half' = half, papers' = papers, low' = low, got' = got, time' = time, restored' = restored,
  }
  action write(c) = all {
    c.due, journal' = journal.union(Set({ who: c.who, id: c.id })), db' = { ...db, changes: db.changes.exclude(Set(c)).union(Set({ ...c, due: false })) },
    copy' = copy, slow' = slow, half' = half, papers' = papers, low' = low, got' = got, made' = made, time' = time, restored' = restored,
  }
  // OUT-2, 4: the door takes the next one, never past one that is not written; the mark and the news are one act
  action tell(c) = all {
    c.n > db.mark, db.changes.forall(o => o.n > db.mark implies o.n >= c.n), not(c.due) or Fault == "beforeJournal", time' = time + 1,
    any {
      db' = { ...db, mark: c.n, news: db.news.union(Set({ ...c, due: false, looks: if (Fault == "clockOfTheDoor") time + 1 else c.looks })) },
      all { Fault == "markFirst", db' = { ...db, mark: c.n } },                     // killed in between
    },
    copy' = copy, journal' = journal, slow' = slow, half' = half, papers' = papers, low' = low, got' = got, made' = made, restored' = restored,
  }
  // the city reads in any order and as often as it likes: OUT-6 needs no order
  action read(c) = all {
    low' = low.set(c.who, if (Fault == "takesLower") c.looks else max(low.get(c.who), c.looks)), got' = got.union(Set(c)),
    db' = db, copy' = copy, journal' = journal, slow' = slow, half' = half, papers' = papers, made' = made, time' = time, restored' = restored,
  }
  def paper(who, looks) = { who: who, looks: looks, ids: owned(db, who), back: db.back.filter(x => x.who == who), life: db.life }
  action state(who) = all {
    Fault != "numberFirstThingsLater", papers.size() < 3, papers' = papers.union(Set(paper(who, if (Fault == "clockOfTheDoor") time else looksOf(db, who)))),
    db' = db, copy' = copy, journal' = journal, slow' = slow, half' = half, low' = low, got' = got, made' = made, time' = time, restored' = restored,
  }
  action number(who) = all {
    Fault == "numberFirstThingsLater", half == Set(), papers.size() < 3, half' = Set({ who: who, looks: looksOf(db, who) }),
    db' = db, copy' = copy, journal' = journal, slow' = slow, papers' = papers, low' = low, got' = got, made' = made, time' = time, restored' = restored,
  }
  action things(h) = all {
    papers' = papers.union(Set(paper(h.who, h.looks))), half' = Set(),
    db' = db, copy' = copy, journal' = journal, slow' = slow, low' = low, got' = got, made' = made, time' = time, restored' = restored,
  }
  // OUT-3: the books are an older copy (here: the one from the beginning), with the journal or without it
  action putBack(lost) = all {
    not(restored), slow == Set(), half == Set(), restored' = true,
    val first = if (Fault == "sameLife") 0 else 100
    val old = { ...copy, first: first, last: first, life: 1 }
    db' = if (lost) old else journal.fold(old, (d, x) => take(d, x, false)),
    journal' = if (lost) Set() else journal,
    copy' = copy, slow' = slow, half' = half, papers' = papers, low' = low, got' = got, made' = made, time' = time,
  }
  action step = any {
    buy, putBack(true), putBack(false),
    { nondet x = db.has.oneOf() payBack(x) }, { nondet c = slow.oneOf() commit(c) }, { nondet c = db.changes.oneOf() any { write(c), tell(c) } },
    { nondet c = db.news.oneOf() read(c) }, { nondet who = People.oneOf() any { state(who), number(who) } }, { nondet h = half.oneOf() things(h) },
  }
  invariant NoneMissing = db.back.forall(x => db.changes.exists(c => c.who == x.who and c.id == x.id)) and db.changes.forall(c => { who: c.who, id: c.id }.in(db.back))
  invariant OnlyWritten = db.changes.forall(c => c.n <= db.mark implies not(c.due))
  // what the mark has passed stands in the news: nothing is skipped by two at once, nothing by a death
  invariant NothingSkipped = db.changes.forall(c => c.n <= db.mark implies db.news.exists(x => x.n == c.n))
  invariant TwiceIsOnce = got.forall(c => low.get(c.who) >= c.looks)
  def counts(p) = p.looks >= low.get(p.who)
  // whoever has read the news of a thing takes no paper with it; and a paper made after everything that was taken so far is good
  invariant OldOnesDie = papers.forall(p => got.exists(c => c.who == p.who and c.id.in(p.ids) and db.changes.exists(o => o.n == c.n)) implies not(counts(p)))
  invariant GoodOnesLive = papers.forall(p => p.life == db.life and db.back.filter(x => x.who == p.who).subseteq(p.back) implies counts(p))
  observation oldOneDied = papers.exists(p => p.ids != Set() and not(counts(p)))
  observation newOneLives = papers.exists(p => p.ids != Set() and p.looks > 0 and counts(p) and low.get(p.who) > 0)
  observation toldAgain = restored and db.news != Set() and got.exists(c => c.n < 100)
}
module none                   { import out(Fault = "none").* }
module afterTheCommit         { import out(Fault = "afterTheCommit").* }
module beforeJournal          { import out(Fault = "beforeJournal").* }
module counterBeforeCommit    { import out(Fault = "counterBeforeCommit").* }
module sameLife               { import out(Fault = "sameLife").* }
module markFirst              { import out(Fault = "markFirst").* }
module takesLower             { import out(Fault = "takesLower").* }
module clockOfTheDoor         { import out(Fault = "clockOfTheDoor").* }
module numberFirstThingsLater { import out(Fault = "numberFirstThingsLater").* }
