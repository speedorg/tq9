// Who may do what at the door, and what two owners can learn from each other. Lines COMM-3, PASS-1 5, BAN-3, BAN-1. Alloy 6.2.
module rights
abstract sig Port {}
one sig Internet, Inside extends Port {}
sig Account {}
sig Secret {}                                // server keys
sig Number {}
sig PlayerKey {}
sig Community { var owner: one Account, var key: lone Secret, var closed: lone Yes }
one sig Yes {}
// what a community holds about a person
sig Card { acct: Account, city: Community, num: Number, pkey: PlayerKey }
var sig Dealt in Card {}                     // cards given so far
var sig Out in Account {}                    // banned

// who knocks: a player with his session, a server with a secret, staff with the staff key, or nobody
abstract sig Caller { port: Port }
sig Player extends Caller { me: Account }
sig Server extends Caller { shows: Secret }
sig StaffMan extends Caller {}
sig Stranger extends Caller {}

abstract sig Fault {}
lone sig AnyOwner, OldKeyLives, StaffOutside, OneNumber, OneKey, ClosedServes, BannedDeals extends Fault {}

pred isServerOf[x: Caller, c: Community] { x in Server and (x.shows = c.key) and (no c.closed or some ClosedServes) }
pred ownsIt[x: Caller, c: Community] { x in Player and x.me not in Out and (x.me = c.owner or some AnyOwner) }
pred isStaff[x: Caller] { x in StaffMan and (x.port = Inside or some StaffOutside) }

pred same { owner' = owner }
pred newKey[x: Caller, c: Community, s: Secret] {
  ownsIt[x, c] and no c.closed and s not in Community.key and (some OldKeyLives implies key' = key else key' = key ++ c->s)
  same and closed' = closed and Dealt' = Dealt and Out' = Out }
pred close[x: Caller, c: Community] {
  ownsIt[x, c] and closed' = closed + c->Yes and key' = key and same and Dealt' = Dealt and Out' = Out }
pred deal[x: Caller, k: Card] {
  x in Player and x.me = k.acct and (k.acct not in Out or some BannedDeals) and no k.city.closed and k not in Dealt
  no d: Dealt | d.acct = k.acct and d.city = k.city
  no OneNumber implies (no d: Dealt | d.num = k.num)
  no OneKey implies (no d: Dealt | d.pkey = k.pkey)
  // the wrong designs: "the number of the account", "one key per PC"
  some OneNumber implies (all d: Dealt | d.acct = k.acct iff d.num = k.num)
  some OneKey implies (all d: Dealt | d.acct = k.acct iff d.pkey = k.pkey)
  Dealt' = Dealt + k and same and key' = key and closed' = closed and Out' = Out }
pred ban[x: Caller, a: Account] {
  isStaff[x] and Out' = Out + a and same and key' = key and closed' = closed and Dealt' = Dealt }
pred nothing { same and key' = key and closed' = closed and Dealt' = Dealt and Out' = Out }
pred act { nothing or some x: Caller {
  some c: Community | close[x, c] or some s: Secret | newKey[x, c, s]
  or some k: Card | deal[x, k]
  or some a: Account | ban[x, a] } }
pred start { no Dealt and no Out and no closed and all disj c, d: Community | no c.key & d.key }

// a secret opens one community; whoever changed something of a community was its owner; the internet never bans
pred oneSecretOneCity { all disj c, d: Community | no c.key & d.key }
pred onlyOwners { all c: Community | (c.key' != c.key or c.closed' != c.closed) implies some p: Player | p.me = c.owner and p.me not in Out }
pred noBanFromOutside { Out' != Out implies some x: StaffMan | x.port = Inside }
pred oldKeyDead { all c: Community, x: Caller, s: Secret | newKey[x, c, s] implies after no y: Server | y.shows = c.key and c.key != s and isServerOf[y, c] }
pred closedIsShut { all c: Community | some c.closed implies no x: Server | isServerOf[x, c] }
pred noNewCardForBanned { all k: Dealt' - Dealt | k.acct not in Out }
// two owners lay everything they were given side by side
pred noLink { all disj j, k: Dealt | j.city != k.city implies (j.num != k.num and j.pkey != k.pkey) }

s_all:  check { (no Fault and start and always act) implies always (oneSecretOneCity and onlyOwners and noBanFromOutside and oldKeyDead and closedIsShut and noNewCardForBanned and noLink) } for 4 but 0 Fault, 1..6 steps
f_owner:  check { (Fault = AnyOwner and start and always act) implies always onlyOwners } for 3 but 1 Fault, 1..4 steps
f_oldkey: check { (Fault = OldKeyLives and start and always act) implies always oldKeyDead } for 3 but 1 Fault, 1..4 steps
f_staff:  check { (Fault = StaffOutside and start and always act) implies always noBanFromOutside } for 3 but 1 Fault, 1..4 steps
f_number: check { (Fault = OneNumber and start and always act) implies always noLink } for 3 but 1 Fault, 1..5 steps
f_pkey:   check { (Fault = OneKey and start and always act) implies always noLink } for 3 but 1 Fault, 1..5 steps
f_closed: check { (Fault = ClosedServes and start and always act) implies always closedIsShut } for 3 but 1 Fault, 1..4 steps
f_banned: check { (Fault = BannedDeals and start and always act) implies always noNewCardForBanned } for 3 but 1 Fault, 1..5 steps
seen: run { no Fault and start and always act and eventually (#Dealt > 1 and some Out and some closed and some disj j, k: Dealt | j.acct = k.acct) } for 4 but 0 Fault, 1..7 steps
