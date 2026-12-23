# 產生隱藏分頁的假資料（全部是編的），給介面開發用。格式見 docs/架構.md 的「隱藏分 API」。
import json, random, time, pathlib
random.seed(7)
here = pathlib.Path(__file__).parent
now = int(time.time() * 1000)
live = json.loads((here / 'live.json').read_text(encoding='utf-8'))
champs = [22, 99, 54, 157, 81, 103, 64, 17, 21, 236]
augs = [1134, 1022, 1045, 1091, 1110, 1205]
people = []
for t in live['teams']:
    for p in t['players']:
        if p['hidden']: continue
        people.append({'key': p['key'], 'name': p['name'], 'tag': 'TW2', 'me': p['me'], 'rating': p['rating'], 'record': p['record'], 'ratingState': 'ready' if p['rating'] else 'few', 'seen': random.randint(1, 9), 'lastSeen': now - random.randint(0, 12) * 86400000})
me = next(p for p in people if p['me'])
def walk(end, n):
    s, out = end, []
    for i in range(n):
        out.append(round(s)); s += random.gauss(-1, 14)
    return out  # 新到舊
def matches(p, n):
    n = min(n, p['record']['games'])
    scores = walk(p['rating']['score'], n) if p['rating'] else [None] * n
    return [{'gameId': 9900000000 + i, 'at': now - i * 9 * 3600000, 'duration': random.randint(700, 1500), 'championId': random.choice(champs), 'win': random.random() < .54, 'kills': random.randint(2, 22), 'deaths': random.randint(2, 14), 'assists': random.randint(5, 40), 'augments': random.sample(augs, 4), 'score': scores[i]} for i in range(n)]
mine = matches(me, 60)
hist = [{'at': m['at'], 'score': m['score'], 'error': 58 + i * .9, 'win': m['win'], 'championId': m['championId']} for i, m in enumerate(mine)][::-1]
others = sorted((p for p in people if not p['me']), key=lambda p: -p['lastSeen'])
def put(name, d): (here / name).write_text(json.dumps(d, ensure_ascii=False, indent=1), encoding='utf-8', newline='\n')
check = {'status': 'few', 'pairs': 18, 'days': 6, 'correlation': None, 'strongerWins': None}
put('rating_overview.json', {'me': {'player': me, 'history': hist}, 'recent': others, 'check': check, 'stored': {'players': 5210, 'matches': 3188}, 'fill': {'enabled': False, 'running': False, 'today': 0}})
put('rating_find.json', {'players': others[:2]})
put('rating_wipe.json', {'ok': True})
for p in people: put(f"rating_player_{p['key']}.json", {'player': p, 'matches': (mine if p['me'] else matches(p, 20))[:40]})
