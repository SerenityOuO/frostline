# 產生「三站平均」的假資料，給網頁測試用。ARAMKit 的數字來自 fixtures/aramkit 的樣本（高分段那份，因為只有它有完整的一位英雄），
# 另外兩站是拿它加亂數編的，不是真的數字。格式見 docs/架構.md 的 /api/avg 與 /api/sources。
import json, pathlib, random
random.seed(11)
here = pathlib.Path(__file__).parent
kit = here.parent / 'aramkit'
read = lambda name: json.loads((kit / name).read_text(encoding='utf-8'))


def put(name, data):
    (here / name).write_text(json.dumps(data, ensure_ascii=False, separators=(',', ':')), encoding='utf-8', newline='\n')
    print(name, (here / name).stat().st_size // 1024, 'KB')


def around(rate, games, share, spread):
    """別站的同一格：場數是原本的一部分，數字差一點點。場數太少就當作沒有。"""
    n = round(games * share * random.uniform(.6, 1.4))
    return None if n < 100 else (round(rate + random.gauss(0, spread), 4), n)


def mix(cells):
    """和 Averages.Mix 一樣：國服兩站按場數合成一份，再和台服平均。"""
    china = [c for c in cells[:2] if c]
    n = sum(c[1] for c in china)
    if not n: return cells[2][0]
    rate = sum(c[0] * c[1] for c in china) / n
    if not cells[2]: return rate
    weight = min(.5, cells[2][1] / (cells[2][1] + 11300))
    return rate + weight * (cells[2][0] - rate)


def ranked(rows, key, shares, spread, names, absent=None):
    """rows：[(編號, 分級, 數字, 場數)]。名次照平均重排，每一級的人數和原本一樣多。absent 是台服沒有的那一個。"""
    tiers = [names['SABCD'.index(t)] for t in sorted((r[1] for r in rows), key='SABCD'.index)]
    out = []
    for id, _, value, games in rows:
        cells = [(value, games), *(around(value, games, share, spread) if share else None for share in shares)]
        if id == absent: cells[2] = None
        out.append({'id': id, 'value': mix(cells), 'samples': sum(c[1] for c in cells if c),
                    'sites': {site: c and {key: c[0], 'games': c[1]} for site, c in zip(('aramkit', 'aramhex', 'arammeta'), cells)}})
    out.sort(key=lambda r: -r['value'])
    return [{'id': r['id'], 'rank': i + 1, 'tier': t, 'winRate': round(r['value'], 6), 'samples': r['samples'], 'sites': r['sites']} for i, (r, t) in enumerate(zip(out, tiers))]


grid = lambda list: [(r['id'], r['tier'], r['winRate'], r['sampleCount']) for r in list]
champions = ranked(grid(read('high-champion-rankings.json')['rows']), 'winRate', (.02, .002), .008, ['T0', 'T1', 'T2', 'T3', 'T4'], absent=22)
champions[-1]['tier'] = None  # 訂不出分界時就會這樣
put('avg_champions.json', {'champions': champions})

augments = read('high-augment-rankings.json')
top = lambda list: ranked(grid(list), 'winRate', (0, .002), .008, 'SABCD')[:60]
put('avg_augments.json', {'all': top(augments['all']), 'stages': {n: top(rows) for n, rows in augments['stages'].items()}})

one = read('high-champion-details-157.json')
me = next(c for c in champions if c['id'] == 157)
usual = one['champion']['stats']['winRate']


def advice(rows, hex):
    lifted = ranked([(r['id'], r['tier'], round(r['winRate'] - usual, 4), r['sampleCount']) for r in rows], 'gain', (.02 if hex else 0, .02), .006, 'SABCD')
    return [{'id': r['id'], 'tier': r['tier'], 'gain': r['winRate'], 'samples': r['samples'], 'general': False, 'sites': r['sites']} for r in lifted] + [
        # 這位英雄太少人拿、改用全部英雄估的
        {'id': rare, 'tier': 'A', 'gain': .021, 'samples': 40, 'general': True, 'sites': {'aramkit': None, 'aramhex': None, 'arammeta': None}}]


known = {r['id'] for r in one['augments']['all']}
rare = next(r['id'] for r in augments['all'] if r['id'] not in known)
put('avg_champion_157.json', {'id': 157, 'winRate': me['winRate'], 'sites': me['sites'],
    'augments': {'all': advice(one['augments']['all'], True), 'stages': {n: advice(rows, False) for n, rows in one['augments']['stages'].items()}}})
put('sources.json', {'bracket': 'all', 'sources': [
    {'id': 'aramkit', 'name': 'ARAMKit', 'server': '國服', 'version': '16.24', 'date': '2026-12-20', 'matches': 12395685, 'used': True, 'reason': None},
    {'id': 'aramhex', 'name': 'AramHex', 'server': '國服', 'version': '16.24', 'date': '2026-12-18', 'matches': 231045, 'used': True, 'reason': None},
    {'id': 'arammeta', 'name': 'AramMeta', 'server': '台服', 'version': '16.23', 'date': None, 'matches': 28470, 'used': False, 'reason': 'version'}]})
