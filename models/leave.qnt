// One player asks to be deleted, takes it back, asks again; his days end while he changes his mind; a restore in between;
// his city hears it in order or from a file that somebody brings at any time. Lines DEL-1 5 7 8 9 of ../SPEC.md.
module leave {
  const Fault: str
  type Act = { kind: str, id: int }                        // lock, stay, gone; id = the number of the deletion
  type Db = { pending: int, over: bool, gone: bool, news: List[Act] }

  var db: Db
  var copy: { d: Db, at: int }                             // an old copy, and how much of the journal it knows
  var journal: List[Act]
  var made: int
  var wish: int                                            // ghost: the last wish he heard "yes" to: a number, or 0 = he stays
  var picked: int                                          // the round has seen that this one is over, and does not hold him yet
  var city: { read: int, locked: int, gone: bool }
  var files: Set[Act]                                      // last words that were fetched; they never go away
  var opened: Set[str]                                     // ghost: what went wrong, by name

  def told(d, a) = { ...d, news: d.news.append(a) }
  def did(d, a) = told(if (a.kind == "lock") { ...d, pending: a.id, over: false } else if (a.kind == "stay") { ...d, pending: 0, over: false } else { ...d, pending: 0, over: false, gone: true }, a)

  action init = all {
    db' = { pending: 0, over: false, gone: false, news: [] }, copy' = { d: { pending: 0, over: false, gone: false, news: [] }, at: 0 }, journal' = [], made' = 0, wish' = 0, picked' = 0,
    city' = { read: 0, locked: 0, gone: false }, files' = Set(), opened' = Set(),
  }
  action same = all { copy' = copy, city' = city, files' = files }
  action act(a) = all { db' = did(db, a), journal' = if (Fault == "stayNotLogged" and a.kind == "stay") journal else journal.append(a) }

  action ask = all { not(db.gone), db.pending == 0, made < 2, act({ kind: "lock", id: made + 1 }), made' = made + 1, wish' = made + 1, picked' = picked, opened' = opened, same }
  action stay = all { not(db.gone), db.pending != 0, act({ kind: "stay", id: db.pending }), wish' = 0, made' = made, picked' = picked, opened' = opened, same }
  // letters that come late once more: of a wish that is over, of a "stay" about an older one. In the right design they do nothing
  action lateAsk = all { Fault == "lateAskIsNew", not(db.gone), db.pending == 0, made == 1, act({ kind: "lock", id: made + 1 }), made' = made + 1, wish' = wish, picked' = picked, opened' = opened, same }
  action lateStay = all { Fault == "stayNamesNone", not(db.gone), db.pending == 2, act({ kind: "stay", id: db.pending }), wish' = wish, made' = made, picked' = picked, opened' = opened, same }
  action days = all { db.pending != 0, db' = { ...db, over: true }, journal' = journal, made' = made, wish' = wish, picked' = picked, opened' = opened, same }
  // the round looks first and holds him second; between the two he may take it back, and even ask anew
  action pick = all { picked == 0, db.over, picked' = db.pending, db' = db, journal' = journal, made' = made, wish' = wish, opened' = opened, same }
  action go = all {
    picked != 0, picked' = 0, made' = made, wish' = wish, same,
    if (not(db.gone) and (Fault == "doesNotLookAgain" or db.pending != 0 and db.over)) all {
      act({ kind: "gone", id: if (db.pending != 0) db.pending else picked }), opened' = opened.union(if (wish == 0) Set("goneThoughHeStayed") else if (not(db.over)) Set("goneTooEarly") else Set()) }
    else all { db' = db, journal' = journal, opened' = opened },
  }
  action backup = all { copy' = { d: db, at: length(journal) }, db' = db, journal' = journal, made' = made, wish' = wish, picked' = picked, city' = city, files' = files, opened' = opened }
  // put back and opened: what the copy does not know is done again out of the journal. What was told before is told again under new numbers
  action restore = all {
    db' = { ...journal.slice(copy.at, length(journal)).foldl(copy.d, (d, a) => did(d, a)), news: db.news.concat(journal.slice(copy.at, length(journal))) },
    journal' = journal, made' = made, wish' = wish, picked' = 0, opened' = opened, same, length(db.news) < 7,
  }
  // an order about another deletion than the open one changes nothing; gone is gone
  def heard(c, a) = if (a.kind == "gone") { ...c, gone: true, locked: 0 } else if (a.kind == "lock") { ...c, locked: if (c.gone) 0 else a.id }
    else if (a.id == c.locked or Fault == "oldWordOpens") { ...c, locked: 0 } else c
  action hear = all {
    city.read < length(db.news), city' = { ...heard(city, db.news[city.read]), read: city.read + 1 },
    db' = db, copy' = copy, journal' = journal, made' = made, wish' = wish, picked' = picked, files' = files, opened' = opened,
  }
  def lastOf(id) = db.news.foldl({ kind: "", id: id }, (m, a) => if (a.id == id) a else m)
  action fetch(id) = all {
    lastOf(id).kind.in(Set("stay", "gone")), files' = files.union(Set(lastOf(id))),
    db' = db, copy' = copy, journal' = journal, made' = made, wish' = wish, picked' = picked, city' = city, opened' = opened,
  }
  action bring(a) = all {
    a.id == city.locked or Fault == "oldWordOpens", city' = heard(city, a),
    opened' = if (a.kind == "stay" and city.locked != 0 and a.id != city.locked) opened.union(Set("openedByAnOldWord")) else opened,
    db' = db, copy' = copy, journal' = journal, made' = made, wish' = wish, picked' = picked, files' = files,
  }
  action step = any { ask, stay, lateAsk, lateStay, days, pick, go, backup, restore, hear, fetch(1), fetch(2), { nondet a = files.oneOf() bring(a) } }

  invariant HisLastWordCounts = opened.intersect(Set("goneThoughHeStayed", "goneTooEarly")) == Set() and (db.gone or db.pending == wish)
  invariant OldWordsOpenNothing = not("openedByAnOldWord".in(opened))
  // whoever has read everything knows it as we do, whatever files were brought before
  invariant CityKnowsTheSame = city.read == length(db.news) implies city.locked == db.pending and city.gone == db.gone
  observation goneAfterASecondWish = db.gone and wish == 2
  observation staysAndIsKnown = made == 1 and wish == 0 and city.read == length(db.news) and city.read > 1
}
module none             { import leave(Fault = "none").* }
module doesNotLookAgain { import leave(Fault = "doesNotLookAgain").* }
module stayNotLogged    { import leave(Fault = "stayNotLogged").* }
module oldWordOpens     { import leave(Fault = "oldWordOpens").* }
module lateAskIsNew     { import leave(Fault = "lateAskIsNew").* }
module stayNamesNone    { import leave(Fault = "stayNamesNone").* }
