# Makes the traces of "quint run --mbt --out-itf" small and plain: one trace per line, each step = what was done, with what, and the state after it.
# plain.py <folder with .itf.json> <door|pass> <most> > ../tests/traces/<name>.jsonl
import json, glob, sys
folder, name, most = sys.argv[1], sys.argv[2], int(sys.argv[3])
def p(v):
    if isinstance(v, list): return [p(x) for x in v]
    if not isinstance(v, dict): return v
    if '#bigint' in v: return int(v['#bigint'])
    if '#set' in v: return [p(x) for x in v['#set']]
    if '#tup' in v: return [p(x) for x in v['#tup']]
    if '#map' in v: return {str(p(k)): p(x) for k, x in v['#map']}
    if 'tag' in v: return None if v['tag'] == 'None' else p(v['value'])
    return {k: p(x) for k, x in v.items() if k != '#meta'}
seen, out = set(), []
for f in sorted(glob.glob(f'{folder}/{name}_*.itf.json')):
    steps = [{'do': s['mbt::actionTaken'], 'pick': {k: x for k, x in p(s['mbt::nondetPicks']).items() if x is not None},
              'state': {k.split('::')[-1]: p(x) for k, x in s.items() if '::door::' in k or '::pass::' in k}} for s in json.load(open(f))['states'][1:]]
    if any(s['do'] == 'restore' for s in steps): continue        # costs a whole restore each; tests/Restore does those
    key = json.dumps([(s['do'], s['pick']) for s in steps])
    if key not in seen: seen.add(key); out.append((len({s['do'] for s in steps}), steps))
out.sort(key=lambda x: -x[0])                                    # the varied ones first
for _, s in out[:most]: print(json.dumps(s, separators=(',', ':')))
