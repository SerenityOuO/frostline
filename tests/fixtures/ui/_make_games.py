# 給戰績的假資料補上擊殺、傷害和兩隊的數字（全部是編的），給介面開發和測試用。場次、輸贏、海克斯、裝備照 games.json 原本寫的。
# 格式見 docs/架構.md 的「自己的戰績」。兩隊的數字只留 TABLES 那幾場，其他的點開會說還沒讀到。
import json, pathlib, random
random.seed(11)
here = pathlib.Path(__file__).parent
data = json.loads((here / 'games.json').read_text(encoding='utf-8'))
games = data['games']
known = json.loads((here.parent / 'aramkit' / 'res-champions.json').read_text(encoding='utf-8'))
pool = sorted(map(int, known))
kits = [(g['champion'], g['augments'], g['items']) for g in games if len(g['items']) >= 5]
TABLES = [games[0]['id'], games[2]['id'], next(g['id'] for g in games if g['result'] == 'remake')]
PENTA, QUADRA, UNREAD = games[7]['id'], games[3]['id'], games[-1]['id']   # 最舊那一場只知道輸贏，沒讀到對戰紀錄
MOST = ['damage', 'taken', 'healed', 'held', 'towers']

def shares(total, n):
    cut = [random.uniform(.6, 1.4) for _ in range(n)]
    out = [int(total * c / sum(cut)) for c in cut]
    out[0] += total - sum(out)
    return out

for g in games:
    if g['result'] is None or g['id'] == UNREAD: g['score'] = None; continue
    size = g['length'] / 1100                       # 打得越久，數字越大
    for_us = random.randint(38, 62) + (8 if g['result'] == 'win' else -6)
    ours, theirs = max(3, int(for_us * size)), max(3, int((95 - for_us) * size))
    blue, me = random.random() < .5, random.randrange(5)
    others = random.sample([c for c in pool if c != g['champion']], 9)
    people = []
    for side, (mine, foes) in enumerate([(ours, theirs), (theirs, ours)]):
        kills, deaths = shares(mine, 5), shares(foes, 5)
        for i in range(5):
            its_me = side == 0 and i == me
            _, augments, items = random.choice(kits)
            if its_me: champion, augments, items = g['champion'], g['augments'], g['items']
            else: champion = others.pop()
            if size < .3: augments, items = augments[:1], items[:2]
            people.append({'champion': champion, 'blue': blue if side == 0 else not blue, 'level': min(18, 3 + int(14 * size)), 'kills': kills[i], 'deaths': deaths[i],
                'assists': int((mine - kills[i]) * random.uniform(.4, .8)), 'damage': int((900 + kills[i] * 2300 + random.randint(0, 14000)) * size), 'taken': int(random.randint(14000, 62000) * size),
                'healed': int(random.choice([0, 900, 4200, 9800, 21000]) * size), 'held': random.randint(0, 48), 'towers': int(random.choice([0, 0, 600, 2400, 6100]) * size), 'gold': int(random.randint(11000, 17500) * size),
                'augments': augments, 'items': items})
    if not blue: people = people[5:] + people[:5]    # 藍方排前面
    at = next(i for i, p in enumerate(people) if p['champion'] == g['champion'] and p['blue'] == blue)
    mine = people[at]
    physical = int(mine['damage'] * (.12 if g['style'] in ('ap', 'burn', 'enchanter') else .78))
    pure = int(mine['damage'] * random.uniform(0, .1))
    team = [p for p in people if p['blue'] == blue]
    g['score'] = {'level': mine['level'], 'kills': mine['kills'], 'deaths': mine['deaths'], 'assists': mine['assists'], 'damage': mine['damage'],
        'physical': physical, 'magic': mine['damage'] - physical - pure, 'pure': pure, 'taken': mine['taken'], 'healed': mine['healed'], 'held': mine['held'], 'towers': mine['towers'], 'gold': mine['gold'],
        'quadras': int(g['id'] == QUADRA), 'pentas': int(g['id'] == PENTA), 'teamKills': sum(p['kills'] for p in team), 'teamDamage': sum(p['damage'] for p in team),
        'best': [k for k in MOST if mine[k] and mine[k] == max(p[k] for p in people)]}
    if g['id'] == TABLES[0]:                         # 有一個人的護腕用過了，號碼會變
        used = next(p for p in people if p is not mine and len(p['items']) == 6)
        used['items'] = [*used['items'][:5], 2421]
    if g['id'] in TABLES:
        (here / f"games_{g['id']}.json").write_text(json.dumps({'me': at, 'fighters': people}, ensure_ascii=False, indent=1) + '\n', encoding='utf-8', newline='\n')

lines = ',\n'.join('    ' + json.dumps(g, ensure_ascii=False) for g in games)
rest = ''.join(f',\n  {json.dumps(k)}: {json.dumps(v)}' for k, v in data.items() if k != 'games')
# 大家的平均（/api/norms），一樣是編的：法師、射手傷害高，坦克扛得多，輔助參團高
NORMS = {157: (.22, .61, 11.2, 39000, 9, 2300), 22: (.23, .60, 10.4, 26000, 31, 2600), 99: (.24, .66, 9.8, 24000, 22, 900), 54: (.16, .64, 10.9, 52000, 34, 1100), 238: (.23, .59, 11.6, 31000, 6, 1500),
    103: (.24, .63, 10.1, 25000, 14, 1200), 86: (.20, .60, 11.8, 47000, 7, 3100), 412: (.10, .74, 11.1, 41000, 28, 500), 81: (.24, .64, 9.6, 24000, 5, 2400), 69: (.25, .62, 9.9, 28000, 19, 1700)}
keys = ['share', 'join', 'deaths', 'taken', 'held', 'towers']
rows = ',\n'.join(f'    "{id}": ' + json.dumps({'of': '16.24', 'games': 1000000 + id * 1000, 'length': 1050, **dict(zip(keys, values))}) for id, values in NORMS.items())
(here / 'norms.json').write_text('{\n  "champions": {\n' + rows + '\n  },\n  "busy": false\n}\n', encoding='utf-8', newline='\n')
(here / 'games.json').write_text('{\n  "games": [\n' + lines + '\n  ]' + rest + '\n}\n', encoding='utf-8', newline='\n')
