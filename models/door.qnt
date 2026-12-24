// Log in, refresh, log out, ban, end of ban, delete, all at the same time. Lines DOOR-1 2 4 5 6 7, BAN-1, DEL-1 of ../SPEC.md.
// Right design: Fault = "none". One outside login (Kim's store number), two programs that serve him at once.
module door {
  const Fault: str
  val Copies = Set(1, 2)          // two requests under way
  val Tickets = Set(1, 2)
  val Grace = 1                   // an old refresh token still works this long
  // a login under way: what it has read. stale (ghost): it read an account, and a ban or deletion came in between.
  // One that read "nobody yet" while the account was made and deleted is simply a new person: found by the model, allowed
  type Way = { on: bool, acct: int, stamp: int, ticket: int, stale: bool }
  // why (ghost): the reason this session must be dead, "" = it may live
  type Session = { id: int, acct: int, stamp: int, ticket: int, ended: bool, why: str }
  type Token = { s: int, gen: int, used: int, off: bool }   // used: when, -1 = not yet; off: taken back
  val Idle: Way = { on: false, acct: 0, stamp: 0, ticket: 0, stale: false }

  var now: int
  var accts: Set[int]             // accounts the login leads to
  var made: int
  var stamp: int
  var shut: bool
  var way: int -> Way
  var burnt: Set[int]
  var sess: Set[Session]
  var toks: Set[Token]
  var seq: int                    // numbers the refresh tokens
  var bad: Set[str]               // ghost: what was let through and should not
  var grace: bool                 // ghost: a lost answer was forgiven

  action init = all {
    now' = 0, accts' = Set(), made' = 0, stamp' = 0, shut' = false, way' = Copies.mapBy(_ => Idle), burnt' = Set(),
    sess' = Set(), toks' = Set(), seq' = 1, bad' = Set(), grace' = false,
  }
  def mark(why) = sess.map(s => if (s.why == "") { ...s, why: why } else s)

  action read(c, t) = all {
    not(way.get(c).on), not(shut), sess.size() < 3,
    not(t.in(burnt)) or Fault == "ticketTwice",
    way' = way.set(c, { on: true, acct: accts.fold(0, (_, a) => a), stamp: stamp, ticket: t, stale: false }),
    now' = now, accts' = accts, made' = made, stamp' = stamp, shut' = shut, burnt' = burnt, sess' = sess, toks' = toks, bad' = bad, grace' = grace, seq' = seq,
  }
  // the token is written later than the reading. Unique keys refuse a second account and a second use of the ticket
  action write(c) = {
    val w = way.get(c)
    val fresh = w.acct == 0
    val clash = or { fresh and accts != Set() and Fault != "twoSteps", w.ticket.in(burnt) and Fault != "ticketTwice" }
    val a = if (fresh) made + 1 else w.acct
    val id = sess.size() + 1
    all {
      w.on, way' = way.set(c, Idle),
      if (clash) all { accts' = accts, made' = made, burnt' = burnt, sess' = sess, toks' = toks }
      else all {
        accts' = if (fresh) accts.union(Set(a)) else accts, made' = if (fresh) a else made, burnt' = burnt.union(Set(w.ticket)),
        sess' = sess.union(Set({ id: id, acct: a, stamp: w.stamp, ticket: w.ticket, ended: false, why: if (w.stale) "outWhileLoggingIn" else "" })),
        toks' = toks.union(Set({ s: id, gen: 0, used: -1, off: false })),
      },
      now' = now, stamp' = stamp, shut' = shut, bad' = bad, grace' = grace, seq' = seq,
    }
  }
  // the check of DOOR-6, in the transaction of the act
  def lives(s) = and {
    not(s.ended),
    Fault == "onlyAtLogin" or and { not(shut), s.acct.in(accts), s.stamp == stamp or Fault == "noStamp" } }

  action use(s) = all {
    lives(s), bad' = if (s.why == "") bad else bad.union(Set(s.why)),
    now' = now, accts' = accts, made' = made, stamp' = stamp, shut' = shut, way' = way, burnt' = burnt, sess' = sess, toks' = toks, grace' = grace, seq' = seq,
  }
  action refresh(t) = {
    val s = sess.filter(x => x.id == t.s).fold({ id: 0, acct: 0, stamp: 0, ticket: 0, ended: true, why: "" }, (_, x) => x)
    val late = t.off or t.used >= 0 and now - t.used > Grace
    // asked again within the grace: what the first asking got is taken back. An honest player never saw it; a thief is seen
    val rest = toks.exclude(Set(t)).map(x => if (t.used >= 0 and x.s == t.s and x.used < 0 and Fault != "graceForBoth") { ...x, off: true } else x)
    all {
      lives(s), seq < 4,
      if (late) all {
        // somebody has a copy: the whole chain ends
        sess' = sess.exclude(Set(s)).union(Set({ ...s, ended: Fault != "keepsChain", why: if (s.why == "") "stolen" else s.why })),
        toks' = toks, grace' = grace, bad' = bad, seq' = seq,
      } else all {
        toks' = rest.union(Set({ ...t, used: if (t.used < 0) now else t.used }, { s: t.s, gen: seq, used: -1, off: false })), seq' = seq + 1,
        grace' = (grace or t.used >= 0), sess' = sess, bad' = if (s.why == "") bad else bad.union(Set(s.why)),
      },
      now' = now, accts' = accts, made' = made, stamp' = stamp, shut' = shut, way' = way, burnt' = burnt,
    }
  }
  action logout(s) = all {
    lives(s), sess' = sess.exclude(Set(s)).union(Set({ ...s, ended: true, why: if (s.why == "") "loggedOut" else s.why })),
    now' = now, accts' = accts, made' = made, stamp' = stamp, shut' = shut, way' = way, burnt' = burnt, toks' = toks, bad' = bad, grace' = grace, seq' = seq,
  }
  val nowStale = Copies.mapBy(c => { ...way.get(c), stale: way.get(c).on and way.get(c).acct != 0 })
  action ban = all {
    not(shut), accts != Set(), stamp < 2, shut' = true, stamp' = stamp + 1, sess' = mark("banned"), way' = nowStale,
    now' = now, accts' = accts, made' = made, burnt' = burnt, toks' = toks, bad' = bad, grace' = grace, seq' = seq,
  }
  action unban = all {
    shut, shut' = false,
    now' = now, accts' = accts, made' = made, stamp' = stamp, way' = way, burnt' = burnt, sess' = sess, toks' = toks, bad' = bad, grace' = grace, seq' = seq,
  }
  action delete = all {
    not(shut), accts != Set(), accts' = Set(), sess' = mark("deleted"), way' = nowStale,
    now' = now, made' = made, stamp' = stamp, shut' = shut, burnt' = burnt, toks' = toks, bad' = bad, grace' = grace, seq' = seq,
  }
  action tick = all { now < 3, now' = now + 1, accts' = accts, made' = made, stamp' = stamp, shut' = shut, way' = way, burnt' = burnt, sess' = sess, toks' = toks, bad' = bad, grace' = grace, seq' = seq }

  action step = any {
    { nondet c = Copies.oneOf() nondet t = Tickets.oneOf() any { read(c, t), write(c) } },
    { nondet s = sess.oneOf() any { use(s), logout(s) } }, { nondet t = toks.oneOf() refresh(t) }, ban, unban, delete, tick,
  }
  invariant OneAccount = accts.size() <= 1
  invariant OutMeansOut = bad.intersect(Set("banned", "loggedOut", "deleted")) == Set()
  invariant NeverBack = not("outWhileLoggingIn".in(bad))
  invariant TheftIsSeen = not("stolen".in(bad))
  // two people never live side by side on one stolen token
  invariant OneLiving = sess.forall(s => s.ended or toks.filter(t => t.s == s.id and t.used < 0 and not(t.off)).size() <= 1)
  invariant TicketOnce = sess.forall(s => sess.forall(z => s.ticket == z.ticket implies s == z))
  observation forgiven = grace
  observation inAgainAfterBan = stamp > 0 and not(shut) and sess.exists(s => s.stamp == stamp)
  observation comesBackAsSomebodyNew = accts.contains(2)
}
module none        { import door(Fault = "none").* }
module twoSteps    { import door(Fault = "twoSteps").* }
module ticketTwice { import door(Fault = "ticketTwice").* }
module onlyAtLogin { import door(Fault = "onlyAtLogin").* }
module noStamp     { import door(Fault = "noStamp").* }
module keepsChain  { import door(Fault = "keepsChain").* }
module graceForBoth { import door(Fault = "graceForBoth").* }
