// Who may touch which paid lot. Lines TILL-13, TILL-20. Alloy 6.2.
module lots
sig Account {}
sig Order {}                                  // at the shop: whose payment it is
one sig Shop { payer: Order -> lone Account }
sig Lot { owner: one Account, order: lone Order }     // no order = a gift of ours, or found
sig Found in Lot {}
var sig Made in Lot {}
var sig Paid in Lot {}                        // made because the shop said "charged"
sig Thing { var who: lone Account, var from: set Lot }
var sig Holds in Thing {}
var sig Wish in Lot {}
one sig Till { var by: lone Caller }          // whose request was carried out in the last step

// who knocks at the till
abstract sig Caller {}
sig Door extends Caller { says: Account }     // the door names whose session it checked
sig Server extends Caller {}                  // a community's machine
sig Staff extends Caller {}
one sig Report extends Caller { tells: set Order }   // what the shop itself says

abstract sig Fault {}
lone sig AnyLot, ServerGives, ServerFinds, WordOfThePlayer, StrangersWish, WrongOwner extends Fault {}

pred same { Made' = Made and Paid' = Paid and Wish' = Wish }
pred rest { Holds' = Holds and who' = who and from' = from }
pred credit[x: Caller, l: Lot] {
  l not in Made and one l.order and no m: Made | m.order = l.order
  (x = Report and l.order in Report.tells) or (some WordOfThePlayer and x in Door and x.says = l.owner)
  (x = Report and no WrongOwner) implies l.owner = Shop.payer[l.order]
  Made' = Made + l and Paid' = (x = Report implies Paid + l else Paid) and Wish' = Wish and rest }
pred gift[x: Caller, l: Lot] {
  l not in Made and no l.order
  l in Found implies ((x in Door and x.says = l.owner) or (some ServerFinds and x in Server)) else (x in Staff or (some ServerGives and x in Server))
  Made' = Made + l and Paid' = Paid and Wish' = Wish and rest }
pred spend[x: Caller, t: Thing] {
  x in Door and t not in Holds and some t.from' and t.from' in Made
  no AnyLot implies t.from'.owner = x.says
  Holds' = Holds + t and who' = who + t->x.says and (all u: Thing - t | u.from' = u.from) and same }
pred ask[x: Caller, l: Lot] {
  l in Made and some l.order and ((x in Door and (x.says = l.owner or some StrangersWish)) or x in Staff)
  Wish' = Wish + l and Made' = Made and Paid' = Paid and rest }
pred nothing { same and rest and no by' }
pred act { nothing or some x: Caller { Till.by' = x and ((some l: Lot | credit[x, l] or gift[x, l] or ask[x, l]) or some t: Thing | spend[x, t]) } }
pred start { no who and no from and no Made and no Paid and no Holds and no Wish and no by and Report.tells in Shop.payer.Account }

pred ownOnly { all t: Holds | t.from.owner in t.who }                                  // nobody spends another's coins
pred paidIsPaid { all l: Made | some l.order implies l in Paid }                       // no bought lot without the shop's word
pred giftNeedsStaff { (some l: Made' - Made - Found | no l.order) implies Till.by' in Staff }
pred foundNeedsDoor { all l: (Made' - Made) & Found | no l.order implies (Till.by' in Door and Till.by'.says = l.owner) }
pred noStrangerWish { all l: Wish' - Wish | Till.by' in Staff or (Till.by' in Door and l.owner in Till.by'.says) }
pred whoPaidHasIt { all l: Paid | l.owner = Shop.payer[l.order] }
pred oneLotPerOrder { all disj l, m: Made | some l.order implies l.order != m.order }

s_lots:   check { (no Fault and start and always act) implies always (ownOnly and paidIsPaid and giftNeedsStaff and foundNeedsDoor and noStrangerWish and oneLotPerOrder and whoPaidHasIt) } for 4 but 0 Fault, 1..6 steps
f_anylot: check { (Fault = AnyLot and start and always act) implies always ownOnly } for 3 but 1 Fault, 1..5 steps
f_server: check { (Fault = ServerGives and start and always act) implies always giftNeedsStaff } for 3 but 1 Fault, 1..4 steps
f_finds:  check { (Fault = ServerFinds and start and always act) implies always foundNeedsDoor } for 3 but 1 Fault, 1..4 steps
f_word:   check { (Fault = WordOfThePlayer and start and always act) implies always paidIsPaid } for 3 but 1 Fault, 1..4 steps
f_wish:   check { (Fault = StrangersWish and start and always act) implies always noStrangerWish } for 3 but 1 Fault, 1..5 steps
f_payer:  check { (Fault = WrongOwner and start and always act) implies always whoPaidHasIt } for 3 but 1 Fault, 1..4 steps
seen_lots: run { no Fault and start and always act and eventually (some t: Holds | #t.from > 1) and eventually some Wish } for 4 but 0 Fault, 1..7 steps
seen_found: run { no Fault and start and always act and eventually some Made & Found and eventually some Made - Found } for 3 but 0 Fault, 1..5 steps
