// The pass while we are away, and the news that reach a community. Lines PASS-2 4 6 7 8, COMM-7. Days, not hours: a pass lives 3.
module pass {
  const Fault: str
  val Life = 3
  val Cities = Set("A", "B")
  type Pass = { city: str, start: int, life: int }                 // all are Kim's
  type News = { n: int, city: str, what: str }          // "kim" = Kim is banned, "bob" = somebody else

  var now: int
  var banned: bool
  var known: Set[str]          // cities where Kim has a number
  var asked: Set[str]          // a pass request that has read "not banned" and has not written yet
  var passes: Set[Pass]
  var last: str -> int         // our counter per city
  var flying: Set[News]        // numbered, not committed
  var news: Set[News]          // committed
  // the city's server
  var read: str -> int         // "everything after N"
  var got: Set[News]
  var clock: str -> int        // its own clock may be set back
  var floor: str -> int        // the latest time it ever knew, moved on by the time its program runs, saved
  var life: int                // number of our restore
  var lifeAt: str -> int       // the one the server knows
  var bad: Set[str]

  action init = all {
    now' = 0, banned' = false, known' = Set(), asked' = Set(), passes' = Set(), last' = Cities.mapBy(_ => 0), flying' = Set(), news' = Set(),
    read' = Cities.mapBy(_ => 0), got' = Set(), clock' = Cities.mapBy(_ => 0), floor' = Cities.mapBy(_ => 0), life' = 0, lifeAt' = Cities.mapBy(_ => 0), bad' = Set(),
  }
  action ask(c) = all {
    not(banned), not(c.in(asked)),
    // right: the account's row is held from reading to writing, so it is one step
    if (Fault == "noLock") all { asked' = asked.union(Set(c)), known' = known, passes' = passes }
    else all { asked' = asked, known' = known.union(Set(c)), passes' = passes.union(Set({ city: c, start: now, life: life })) },
    now' = now, banned' = banned, last' = last, flying' = flying, news' = news, read' = read, got' = got, clock' = clock, floor' = floor, life' = life, lifeAt' = lifeAt, bad' = bad,
  }
  action give(c) = all {
    c.in(asked), asked' = asked.exclude(Set(c)), known' = known.union(Set(c)), passes' = passes.union(Set({ city: c, start: now, life: life })),
    now' = now, banned' = banned, last' = last, flying' = flying, news' = news, read' = read, got' = got, clock' = clock, floor' = floor, life' = life, lifeAt' = lifeAt, bad' = bad,
  }
  // right: the city's row is held until the commit, so nobody else can take the next number meanwhile
  def free(c) = Fault == "sequence" or flying.forall(f => f.city != c)
  action ban = all {
    not(banned), known.forall(free), banned' = true,
    last' = Cities.mapBy(c => if (c.in(known)) last.get(c) + 1 else last.get(c)),
    flying' = flying.union(known.map(c => { n: last.get(c) + 1, city: c, what: "kim" })),
    now' = now, known' = known, asked' = asked, passes' = passes, news' = news, read' = read, got' = got, clock' = clock, floor' = floor, life' = life, lifeAt' = lifeAt, bad' = bad,
  }
  action banBob = all {
    free("A"), last.get("A") < 2, last' = last.set("A", last.get("A") + 1), flying' = flying.union(Set({ n: last.get("A") + 1, city: "A", what: "bob" })),
    now' = now, banned' = banned, known' = known, asked' = asked, passes' = passes, news' = news, read' = read, got' = got, clock' = clock, floor' = floor, life' = life, lifeAt' = lifeAt, bad' = bad,
  }
  action commit(w) = all {
    news' = news.union(flying.filter(f => f.what == w)), flying' = flying.filter(f => f.what != w), flying.exists(f => f.what == w),
    now' = now, banned' = banned, known' = known, asked' = asked, passes' = passes, last' = last, read' = read, got' = got, clock' = clock, floor' = floor, life' = life, lifeAt' = lifeAt, bad' = bad,
  }
  action fetch(c) = {
    val new = news.filter(m => m.city == c and m.n > read.get(c))
    all {
      got' = got.union(new), read' = read.set(c, new.fold(read.get(c), (m, x) => if (x.n > m) x.n else m)), floor' = floor.set(c, if (floor.get(c) > now) floor.get(c) else now), lifeAt' = lifeAt.set(c, life), life' = life,
      now' = now, banned' = banned, known' = known, asked' = asked, passes' = passes, last' = last, flying' = flying, news' = news, clock' = clock, bad' = bad,
    }
  }
  action day = all {
    now < 4, now' = now + 1, clock' = Cities.mapBy(c => clock.get(c) + 1), floor' = Cities.mapBy(c => floor.get(c) + 1), life' = life, lifeAt' = lifeAt,
    banned' = banned, known' = known, asked' = asked, passes' = passes, last' = last, flying' = flying, news' = news, read' = read, got' = got, bad' = bad,
  }
  action clockBack = all {
    clock.get("A") > 0, clock' = clock.set("A", 0),
    now' = now, banned' = banned, known' = known, asked' = asked, passes' = passes, last' = last, flying' = flying, news' = news, read' = read, got' = got, floor' = floor, life' = life, lifeAt' = lifeAt, bad' = bad,
  }
  // we are put back from a copy that does not know yet that Kim was in these cities
  action restore = all {
    life == 0, flying == Set(), asked == Set(), not(banned), life' = 1, known' = Set(),
    now' = now, banned' = banned, asked' = asked, passes' = passes, last' = last, flying' = flying, news' = news, read' = read, got' = got, clock' = clock, floor' = floor, lifeAt' = lifeAt, bad' = bad,
  }
  action join(c, p, who) = {
    val t = if (Fault == "believesClock" or floor.get(c) < clock.get(c)) clock.get(c) else floor.get(c)
    all {
      p.city == c or Fault == "anyServer",
      // only he can sign the server's fresh number; "between" is a false city that hands his proof on, and the key he signed with it is the false one
      who == "kim" or Fault == "noProof" or who == "between" and Fault == "noCityKey",
      t < p.start + Life,
      p.life >= lifeAt.get(c) or Fault == "oldLife",
      not(got.exists(g => g.city == c and g.what == "kim")),
      bad' = bad.union(Set(
        if (who != "kim") "thief" else "", if (p.city != c) "wrongCity" else "",
        if (p.start + Life <= now) "after72" else "").exclude(Set(""))),
      now' = now, banned' = banned, known' = known, asked' = asked, passes' = passes, last' = last, flying' = flying, news' = news,
      read' = read, got' = got, clock' = clock, floor' = floor, life' = life, lifeAt' = lifeAt,
    }
  }
  action step = any {
    { nondet c = Cities.oneOf() any { ask(c), give(c), fetch(c), { nondet p = passes.oneOf() nondet w = Set("kim", "thief", "between").oneOf() join(c, p, w) } } },
    ban, banBob, { nondet w = Set("kim", "bob").oneOf() commit(w) }, day, clockBack, restore,
  }
  // whoever has read all there is knows that he is banned, wherever a pass of his is around
  invariant EverybodyHears = Cities.forall(c =>
    banned and flying == Set() and lifeAt.get(c) == life and passes.exists(p => p.city == c and (p.life == life or Fault == "oldLife")) and news.forall(m => m.city == c implies m.n <= read.get(c))
      implies got.exists(g => g.city == c and g.what == "kim"))
  invariant NothingSkipped = Cities.forall(c => news.forall(m => m.city == c and m.n <= read.get(c) implies m.in(got)))
  invariant OnlyTheHolder = not("thief".in(bad))
  invariant OnlyThisCity = not("wrongCity".in(bad))
  invariant AtMost72 = not("after72".in(bad))
  observation inBothCities = passes.exists(p => p.city == "A") and passes.exists(p => p.city == "B")
  observation hearsLate = got.exists(g => g.what == "kim") and passes.exists(p => p.start + Life > now)
  observation twoNews = news.size() > 2
}
module none          { import pass(Fault = "none").* }
module noLock        { import pass(Fault = "noLock").* }
module sequence      { import pass(Fault = "sequence").* }
module noProof       { import pass(Fault = "noProof").* }
module noCityKey     { import pass(Fault = "noCityKey").* }
module anyServer     { import pass(Fault = "anyServer").* }
module oldLife       { import pass(Fault = "oldLife").* }
module believesClock { import pass(Fault = "believesClock").* }
