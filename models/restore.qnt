// The backend is put back from an old copy, also twice, also the same copy, also with the journal gone.
// Lines SHELL-2 4 5 13, COMM-8 10, DEL-5, DOOR-11. Kim is banned, freed, banned again; Eve is deleted.
module restore {
  const Fault: str
  type Act = { id: int, no: int, who: str, what: str }     // id is a ghost: the true order. no: given under the lock of the account
  type News = { n: int, id: int }
  type Db = { acts: Set[Act], due: Set[int], news: Set[News], count: int, life: int, beat: int, thief: bool }
  type File = { acts: Set[Act], life: int, beat: int, there: bool }     // the journal at another place

  var db: Db
  var copy: Db
  var file: File
  var made: int
  var said: Set[int]                        // acts whose asker heard "done"
  var got: Set[News]                        // what the city's server has read
  var open: bool
  var times: int                            // how often put back
  var thrown: bool                          // ghost: Kim ended all sessions, and a beat came after it
  val Empty: Db = { acts: Set(), due: Set(), news: Set(), count: 0, life: 0, beat: 0, thief: true }
  val Gone: File = { acts: Set(), life: 0, beat: 0, there: false }   // the very first start makes the file by hand; no file = shut
  action init = all {
    db' = Empty, copy' = Empty, file' = { acts: Set(), life: 0, beat: 0, there: true }, made' = 0, said' = Set(), got' = Set(), open' = true, times' = 0, thrown' = false,
  }
  def top(s) = s.fold(0, (m, a) => if (a.no > m) a.no else m)
  def add(d, a) = { ...d, acts: d.acts.union(Set(a)), news: d.news.union(Set({ n: d.life * 100 + d.count + 1, id: a.id })), count: d.count + 1 }
  def last(d, who) = d.acts.filter(a => a.who == who).fold({ id: 0, no: 0, who: who, what: "" }, (m, a) => if (a.no > m.no) a else m)
  // the two sides fit: nothing in the journal that we do not know, nothing written that is gone, not older than its last beat
  def fits(d, f) = and {
    f.acts.subseteq(d.acts), f.beat <= d.beat, f.life <= d.life,
    Fault == "trustsEmptyFile" or f.there and d.acts.filter(a => not(a.id.in(d.due))).subseteq(f.acts) and d.beat <= f.beat }

  action act(who, what) = all {
    open, made < 3, last(db, who).what != what, last(db, who).what != "" or what != "unban",
    val a = { id: made + 1, no: top(db.acts) + 1, who: who, what: what }
    val d = add(db, a)
    db' = { ...d, due: d.due.union(Set(a.id)) }, made' = made + 1,
    copy' = copy, file' = file, said' = said, got' = got, open' = open, times' = times, thrown' = thrown,
  }
  // two at once: Kim's number in the journal comes first, Eve's news number does (two different locks)
  action actTwo = all {
    open, made < 2, last(db, "kim").what != "ban", last(db, "eve").what == "",
    val k = { id: made + 1, no: top(db.acts) + 1, who: "kim", what: "ban" }
    val e = { id: made + 2, no: top(db.acts) + 2, who: "eve", what: "delete" }
    val d = add(add(db, e), k)
    db' = { ...d, due: d.due.union(Set(k.id, e.id)) }, made' = made + 2,
    copy' = copy, file' = file, said' = said, got' = got, open' = open, times' = times, thrown' = thrown,
  }
  // append first, mark later: a kill in between only doubles a line
  action toJournal(a) = all { open, a.id.in(db.due), file' = { ...file, acts: file.acts.union(Set(a)) }, db' = db, copy' = copy, made' = made, said' = said, got' = got, open' = open, times' = times, thrown' = thrown }
  action mark(a) = all { open, a.id.in(db.due), a.in(file.acts), db' = { ...db, due: db.due.exclude(Set(a.id)) }, copy' = copy, file' = file, made' = made, said' = said, got' = got, open' = open, times' = times, thrown' = thrown }
  action say(a) = all {
    open, not(a.id.in(db.due)) or Fault == "yesBeforeJournal", said' = said.union(Set(a.id)),
    db' = db, copy' = copy, file' = file, made' = made, got' = got, open' = open, times' = times, thrown' = thrown,
  }
  action endAll = all { open, db.thief, db' = { ...db, thief: false }, copy' = copy, file' = file, made' = made, said' = said, got' = got, open' = open, times' = times, thrown' = thrown }
  // once a minute both sides are counted on
  action beat = all {
    open, db.beat < 2, Fault != "noBeat", db' = { ...db, beat: db.beat + 1 }, file' = { ...file, beat: db.beat + 1 }, thrown' = (thrown or not(db.thief)),
    copy' = copy, made' = made, said' = said, got' = got, open' = open, times' = times,
  }
  // without beats the promise would have to hold at once
  action noBeatNeeded = all { Fault == "noBeat", open, not(db.thief), thrown' = true, db' = db, copy' = copy, file' = file, made' = made, said' = said, got' = got, open' = open, times' = times }
  def heardTop = got.fold(0, (m, g) => if (g.n > m) g.n else m)
  def ready = db.news.filter(x => Fault == "newsBeforeJournal" or db.news.forall(y => y.n <= x.n implies not(y.id.in(db.due))))
  action fetch = all { open, got' = got.union(ready.filter(x => x.n > heardTop)), db' = db, copy' = copy, file' = file, made' = made, said' = said, open' = open, times' = times, thrown' = thrown }
  action backup = all { open, copy' = db, db' = db, file' = file, made' = made, said' = said, got' = got, open' = open, times' = times, thrown' = thrown }
  action putBack = all {
    times < 2, times' = times + 1, db' = copy, open' = (Fault == "opensAnyway" or fits(copy, file)),
    copy' = copy, file' = file, made' = made, said' = said, got' = got, thrown' = thrown,
  }
  // the copy comes back, and the folder with the journal was on the dead machine
  action allGone = all {
    times < 2, times' = 2, db' = copy, file' = Gone, open' = fits(copy, Gone),
    copy' = copy, made' = made, said' = said, got' = got, thrown' = thrown,
  }
  action catchUp = all {
    not(open), file.there, db.acts.filter(a => not(a.id.in(db.due))).subseteq(file.acts), file.beat >= db.beat,   // else a person must decide
    open' = true,
    val gone = if (Fault == "forgetsToReplay") Set() else file.acts.exclude(db.acts)
    val life = if (Fault == "sameLife") db.life else if (Fault == "lifeFromCopy") db.life + 1 else (if (file.life > db.life) file.life else db.life) + 1
    val fresh = { ...db, life: life, count: if (life == db.life) db.count else 0, beat: file.beat, thief: if (Fault == "keepsSessions") db.thief else false }
    all {
      // by its number, never by its place in the file
      db' = gone.fold(fresh, (d, a) => add(d, if (Fault == "fileOrder" and a.who == "kim") { ...a, no: 100 - a.no } else a)),
      file' = { ...file, life: life },
    },
    copy' = copy, made' = made, said' = said, got' = got, times' = times, thrown' = thrown,
  }
  action step = any {
    act("kim", "ban"), act("kim", "unban"), act("eve", "delete"), actTwo, endAll, beat, noBeatNeeded, fetch, backup, putBack, allGone, catchUp,
    { nondet a = db.acts.oneOf() any { toJournal(a), mark(a), say(a) } },
  }
  invariant DoneStaysDone = open implies said.forall(i => db.acts.exists(a => a.id == i))
  invariant LastWordCounts = open implies db.acts.forall(a => db.acts.forall(b => a.who == b.who and a.id < b.id implies a.no < b.no))
  invariant NewsGoOn = open implies and {
    db.news.forall(x => got.forall(g => g.n == x.n implies g.id == x.id)),              // no number means two things
    db.news.forall(x => x.n <= heardTop implies got.exists(g => g.id == x.id)) }        // nothing new hides below what was read
  invariant ThiefStaysOut = open and thrown implies not(db.thief)
  observation shutAfterRestore = times > 0 and not(open)
  observation openTwice = times == 2 and open and db.life == 2 and said != Set()
  observation bannedAgain = open and times > 0 and last(db, "kim").id == 3
}
module none              { import restore(Fault = "none").* }
module yesBeforeJournal  { import restore(Fault = "yesBeforeJournal").* }
module opensAnyway       { import restore(Fault = "opensAnyway").* }
module forgetsToReplay   { import restore(Fault = "forgetsToReplay").* }
module sameLife          { import restore(Fault = "sameLife").* }
module lifeFromCopy      { import restore(Fault = "lifeFromCopy").* }
module newsBeforeJournal { import restore(Fault = "newsBeforeJournal").* }
module fileOrder         { import restore(Fault = "fileOrder").* }
module trustsEmptyFile   { import restore(Fault = "trustsEmptyFile").* }
module keepsSessions     { import restore(Fault = "keepsSessions").* }
module noBeat            { import restore(Fault = "noBeat").* }
