// Whose coins may lie in a common purchase, and who may do what with it. Lines SHARE-1, SHARE-7. Alloy 6.2.
module share
sig Account {}
sig City { knows: Person -> lone Account }
sig Person {}
sig Lot { owner: one Account }
sig Common { opener: one Account, city: one City, named: some Account }
var sig Open in Common {}
var sig Whole in Common {}
sig Share { of: one Common, who: one Account, var from: set Lot }
var sig Paid in Share {}
one sig Till { var by: lone Account, var told: Account -> Person, var bare: Account -> Account }      // who asked in the last step, and what the answers have told to whom

abstract sig Fault {}
lone sig OthersLot, LeaderPays, AnybodyJoins, AnybodyCloses, TellsAccount extends Fault {}

fact shape {
  all c: City, disj p, q: Person | c.knows[p] != c.knows[q] or no c.knows[p]
  all c: Common | c.opener in c.named and c.named in c.city.knows[Person]
}
pred same { Open' = Open and Whole' = Whole and Paid' = Paid and from' = from }
pred tell[a: Account, c: Common] {
  Till.told' = Till.told + a->(c.city.knows.(c.named))
  Till.bare' = (some TellsAccount implies Till.bare + a->(c.named - a) else Till.bare) }
// whose lots pay: his own
pred pays[s: Share, a: Account] {
  s not in Paid and some s.from' and Paid' = Paid + s and (all o: Share - s | o.from' = o.from)
  s.who = a
  some OthersLot or (some LeaderPays and s.from'.owner = s.of.opener) or s.from'.owner = a }
pred opens[a: Account, c: Common, s: Share] {
  c not in Open + Whole and no of.c & Paid and c.opener = a and s.of = c and pays[s, a]
  Open' = Open + c and Whole' = Whole and tell[a, c] }
pred join[a: Account, c: Common, s: Share] {
  c in Open and s.of = c and pays[s, a] and no x: Paid | x.of = c and x.who = a
  some AnybodyJoins or a in c.named
  (c.named in (Paid'  & of.c).who) implies (Open' = Open - c and Whole' = Whole + c) else (Open' = Open and Whole' = Whole)
  tell[a, c] }
pred leave[a: Account, s: Share] {
  s in Paid and s.of in Open and s.who = a
  Paid' = Paid - s and from' = from and Open' = Open and Whole' = Whole and tell[a, s.of] }
pred close[a: Account, c: Common] {
  c in Open and (some AnybodyCloses or a = c.opener)
  Open' = Open - c and Whole' = Whole and Paid' = Paid - of.c and from' = from and tell[a, c] }
pred act { (same and no by' and told' = told and bare' = bare) or some a: Account { Till.by' = a and ((some c: Common, s: Share | opens[a, c, s] or join[a, c, s]) or (some s: Share | leave[a, s]) or some c: Common | close[a, c]) } }
pred start { no Open and no Whole and no Paid and no from and no by and no told and no bare }

pred ownCoins { all s: Paid | s.from.owner in s.who }                                 // SHARE-1
pred onlyNamed { all s: Paid | s.who in s.of.named }                                  // SHARE-7
pred onlyHeCloses { all c: Open - Open' - Whole' | Till.by' = c.opener }
pred namesOnly { no Till.bare }                                                       // nobody hears an account number of another
pred tellsTheNamed { all a: Account, p: Till.told[a] | some c: Common | a in c.named and p in c.city.knows.(c.named) }

s_share:   check { (no Fault and start and always act) implies always (ownCoins and onlyNamed and onlyHeCloses and namesOnly and tellsTheNamed) } for 3 but 0 Fault, 1..6 steps
f_others:  check { (Fault = OthersLot and start and always act) implies always ownCoins } for 3 but 1 Fault, 1..4 steps
f_leader:  check { (Fault = LeaderPays and start and always act) implies always ownCoins } for 3 but 1 Fault, 1..4 steps
f_anybody: check { (Fault = AnybodyJoins and start and always act) implies always onlyNamed } for 3 but 1 Fault, 1..4 steps
f_closes:  check { (Fault = AnybodyCloses and start and always act) implies always onlyHeCloses } for 3 but 1 Fault, 1..4 steps
f_tells:   check { (Fault = TellsAccount and start and always act) implies always namesOnly } for 3 but 1 Fault, 1..4 steps
seen_share: run { no Fault and start and always act and eventually some Whole and eventually (some s: Paid | #s.from > 1) } for 3 but 0 Fault, 1..6 steps
