# -*- coding: utf-8 -*-
"""產生測試向量 tests/fixtures/rating/*.json，給 C# 版核對用（只用標準函式庫，結果固定可重現）。

對局用小型隨機世界產生，玩家編號是假的，沒有任何真實玩家資料。x 以整數 x32 存（實際值 = x32 / 32）。
用法：python make_vectors.py [輸出資料夾]
"""
from __future__ import annotations
import json, math, os, random, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import frostline_rating as fr
import build_weights as bw
import selfcheck as sc

OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "tests", "fixtures", "rating")


def dump(name, obj):
    os.makedirs(OUT, exist_ok=True)
    p = os.path.join(OUT, name)
    with open(p, "w", encoding="utf-8", newline="\n") as f:
        json.dump(obj, f, ensure_ascii=False, separators=(",", ":"))
    print(f"寫出 {name}  {os.path.getsize(p)/1024:.1f} KB")


def mini_world(seed, n_players=1500, n_games=2500, tol=0.4):
    """極小的配對世界：朋友圈＋組隊＋依分數配對，x 依分數偏移。"""
    r = random.Random(seed)
    z, circle = [], []
    while len(z) < n_players:
        c = r.gauss(0, 1)
        k = r.choice((1, 2, 3, 4, 5))
        ids = list(range(len(z), len(z) + k))
        for _ in ids:
            z.append(math.sqrt(.35) * c + math.sqrt(.65) * r.gauss(0, 1))
            circle.append(ids)
    games, t = [], 0
    while len(games) < n_games:
        t += 20
        units, busy = [], set()
        for _ in range(150):
            a = r.randrange(len(z))
            if a in busy:
                continue
            u = [a]
            for f in circle[a]:
                if f != a and f not in busy and r.random() < .5:
                    u.append(f)
            u = u[:5]
            busy.update(u)
            units.append(u)
        units.sort(key=lambda u: sum(z[p] for p in u) / len(u) + r.gauss(0, tol))
        A, B = [], []
        for u in units:
            if len(A) + len(u) <= 5 and len(A) <= len(B):
                A += u
            elif len(B) + len(u) <= 5:
                B += u
            elif len(A) + len(u) <= 5:
                A += u
            if len(A) == 5 and len(B) == 5:
                pl = A + B
                d = sum(z[p] for p in A) / 5 - sum(z[p] for p in B) / 5
                shift = r.gauss(0, .14)
                x32 = [max(-127, min(127, round(32 * (.2 * z[p] + shift + r.gauss(0, .61))))) for p in pl]
                games.append(dict(gid=10_000 + len(games), t=t, win0=r.random() < 1 / (1 + math.exp(-1.15 * d)), players=pl, x32=x32))
                A, B = [], []
    return games, z


def to_game(g):
    return fr.Game(g["gid"], g["t"], list(g["players"]), g["win0"], None if g["x32"] is None else [v / 32 for v in g["x32"]])


def lobby_case(name, note, lobby, games, cfg=None):
    store = fr.GameStore([to_game(g) for g in games])
    r = fr.rate_lobby(lobby, store, cfg)
    return {"name": name, "note": note, "cfg": cfg or {}, "lobby": lobby,
            "games": [[g["gid"], g["t"], int(g["win0"]), g["players"], g["x32"]] for g in games], "expected": r}


def main():
    c = fr.DEFAULT
    prim = {"tolerance": 1e-9, "default_cfg": c, "through": [], "style_evidence": [], "party_corr2": [], "cholesky_inverse": []}
    for prec, info, c2 in ((0, 0, .8), (0, 1, .8), (.5, .3, .8), (5, -4, .7), (120, 90, .8), (3, 2, 1.0)):
        prim["through"].append({"in": [prec, info, c2, math.sqrt(c2)], "out": fr.through(prec, info, c2, math.sqrt(c2))})
    for n, s in ((0, 0), (1, .4), (20, 3.0), (50, -11.5), (400, 60.0)):
        prim["style_evidence"].append({"in": [n, s], "out": fr.style_evidence(n, s, c)})
    prim["party_corr2"] = [{"in": k, "out": fr.party_corr2(k, c)} for k in range(1, 6)]
    A = [[4, 1, .5], [1, 3, -.2], [.5, -.2, 2.5]]
    prim["cholesky_inverse"].append({"in": A, "out": fr.cholesky_inverse(A)})
    dump("primitives.json", prim)

    # 組隊判定：直接給同隊／對戰場數
    lob = list(range(1, 11))
    cases = []
    for note, same, opp, inc in (
            ("同隊 2 場、沒對過 → 組隊（現在這場不算在內）", [[1, 2, 2]], [], 0),
            ("歷史場本身已算進去，同隊 2 場還不夠", [[1, 2, 2]], [], 1),
            ("同隊 4 場、對過 1 場，比例 0.8 剛好達標", [[3, 4, 4]], [[3, 4, 1]], 0),
            ("同隊 3 場、對過 1 場，比例 0.75 不達標", [[3, 4, 3]], [[3, 4, 1]], 0),
            ("1-2、2-3 有關係就串成三人小隊", [[1, 2, 5], [2, 3, 5]], [], 0),
            ("以前常一起、現在在不同隊，不算組隊", [[1, 6, 9]], [], 0),
            ("兩隊各有一組", [[4, 5, 3], [9, 10, 2], [6, 7, 1]], [], 0)):
        s = {fr.pair_key(a, b): n for a, b, n in same}
        o = {fr.pair_key(a, b): n for a, b, n in opp}
        cases.append({"note": note, "players": lob, "same": same, "opp": opp, "include_self": inc, "units": [list(u) for u in fr.parties_of(lob, s, o, c, inc)]})
    dump("parties.json", {"cases": cases})

    # 整場推估
    games, z = mini_world(7)
    cases = []
    for idx, n, name in ((2300, 20, "冷啟動：10 人各最近 20 場"), (2400, 50, "10 人各最近 50 場")):
        cur = games[idx]
        ids = set()
        for p in cur["players"]:
            ids.update([i for i in range(idx) if p in games[i]["players"]][-n:])
        cases.append(lobby_case(name, "一般情況", cur["players"], [games[i] for i in sorted(ids)]))
    base = cases[0]
    few = [g for i, g in enumerate(games[:2300]) if set(g["players"]) & set(base["lobby"][:4])][-40:]
    cases.append(lobby_case("部分玩家沒有紀錄", "後面幾人查不到戰績 → 資料不足，不給數字", base["lobby"], few))
    cases.append(lobby_case("完全沒有資料", "全部資料不足；z=0、sd 接近 1", list(range(1, 11)), []))
    nox = [dict(g, x32=None) if i % 3 == 0 else g for i, g in enumerate([dict(gid=a, t=b, win0=bool(w), players=p, x32=x) for a, b, w, p, x in base["games"]])]
    cases.append(lobby_case("部分對局沒有選擇分數", "舊版本沒有權重表時 x 為 null，仍用到勝負", base["lobby"], nox))
    dup = [dict(gid=a, t=b, win0=bool(w), players=p, x32=x) for a, b, w, p, x in base["games"]]
    cases.append(lobby_case("重複對局＋亂序加入", "同一場重複送進來要略過；加入順序不影響結果", base["lobby"], list(reversed(dup)) + dup[:15]))
    cases.append(lobby_case("不用勝負", "win_beta = 0", base["lobby"], dup, {"win_beta": 0.0}))
    cases.append(lobby_case("排行檔模式的參數", "含不是 0 的零點 x_center", base["lobby"], dup, {**fr.RANKINGS_ONLY, "x_center": -0.02}))
    # 已隱藏或選角階段還不知道是誰：用負數編號代替，10 個位置都要填滿、編號不可重複
    hid = base["lobby"][:5] + [-6, -7, -8, -9, -10]
    cases.append(lobby_case("只知道自己這隊", "對面 5 人用負數編號代替，不會有分數，也不影響己方", hid, [g for g in dup if set(g["players"]) & set(hid)]))
    dump("lobbies.json", {"tolerance": 1e-6, "cases": cases})

    # 權重：用合成次數檢查公式
    allc = {"champion": {"stats": {"sampleCount": 10000}},
            "summoners": [{"spells": [{"id": 4}, {"id": 32}], "sampleCount": 7000}, {"spells": [{"id": 6}, {"id": 4}], "sampleCount": 3000}],
            "augments": {"all": [{"id": 1001, "sampleCount": 9000}, {"id": 1002, "sampleCount": 12000}, {"id": 1003, "sampleCount": 7000}, {"id": 1004, "sampleCount": 40}]},
            "items": {"filtered": {"all": [{"id": 3031, "sampleCount": 8000}, {"id": 3036, "sampleCount": 5000}, {"id": 6672, "sampleCount": 3000}]}}}
    high = {"champion": {"stats": {"sampleCount": 2400}},
            "summoners": [{"spells": [{"id": 32}, {"id": 4}], "sampleCount": 1500}, {"spells": [{"id": 4}, {"id": 6}], "sampleCount": 900}],
            "augments": {"all": [{"id": 1001, "sampleCount": 2700}, {"id": 1002, "sampleCount": 2400}, {"id": 1003, "sampleCount": 1700}]},
            "items": {"filtered": {"all": [{"id": 3031, "sampleCount": 1800}, {"id": 3036, "sampleCount": 1500}, {"id": 6672, "sampleCount": 600}]}}}
    det, d, v = bw.champion_tables(allc, high)
    wc = bw.table({"51": 6000, "99": 4000}, {"51": 1400, "99": 1100})[0]
    sig = {"champion": [.05, .05], "augment_each": [.04, .04]}
    W = {"champion": {k: round(x, 4) for k, x in wc.items()}, "global_augment": {"1001": .1, "1002": -.05}, "detail": {"51": det}, "x_clip": bw.X_CLIP}
    ex = [dict(champion=51, spells=[32, 4], augments=[1001, 1003, 0, 0], items=[3031, 3036, 0, 0, 0, 0]),
          dict(champion=51, spells=[4, 7], augments=[9999], items=[1]), dict(champion=99, spells=[4, 6], augments=[1001, 1002], items=[3031]), dict(champion=12345, spells=[4, 6], augments=[], items=[])]
    dump("weights.json", {"tolerance": 1e-9, "note": "次數是合成的，只用來核對公式", "all": allc, "high": high, "champion_counts": {"all": {"51": 6000, "99": 4000}, "high": {"51": 1400, "99": 1100}},
                          "expected": W, "scores": [{"in": e, "x": bw.score(W, **e)} for e in ex],
                          "rankings_config": {"signal": sig, "augments_per_game": 4.1, "out": bw.rankings_config({"rankings_signal": sig}, 4.1)},
                          "scores_with_center": {"x_center": -.02, "scores": [{"in": e, "x": bw.score({**W, "x_center": -.02}, **e)} for e in ex]},
                          "local_center": {"champion_games": {"51": 700, "99": 300, "7": 100}, "augment_games": {"1001": 2000, "1002": 2100, "5": 100},
                                           "out": bw.local_center(W, {"51": 700, "99": 300, "7": 100}, {"1001": 2000, "1002": 2100, "5": 100})}})

    # 自我檢驗：只核對沒有亂數的數值
    gs = [dict(gid=g["gid"], t=g["t"], players=g["players"], win0=g["win0"], x=[v / 32 for v in g["x32"]]) for g in games[:900]]
    r = sc.run(gs, quiet=True)
    keep = {k: r[k] for k in ("games", "core_players", "pairs", "days", "corr_same_game_own", "corr_same_game_net", "win_direction", "x_mean", "suggest")}
    judge = []
    for note, pairs, days, own, net, dnet, wn, wh in (
            ("資料太少", 150, 9, [.01, .2], [.01, .2], [.01, .2], 50, .6),
            ("天數太少", 5000, 7, [.01, .2], [.01, .2], [.01, .2], 500, .55),
            ("一般通過", 20000, 25, [.01, .05], [.03, .10], [.03, .09], 1400, .508),
            ("相關通過但勝負略微相反，先不下結論", 20000, 25, [.01, .05], [.03, .10], [.03, .09], 1400, .48),
            ("分數高的反而常輸 → 不通過", 20000, 25, [.01, .05], [.03, .10], [.03, .09], 1400, .47),
            ("配對很鬆：同場相關看不出來，但勝負明顯正確 → 通過", 17000, 25, [-.01, .02], [-.01, .04], [-.02, .05], 800, .56),
            ("沒有相關、和勝負也無關 → 不通過", 25000, 25, [-.01, .01], [-.02, .02], [-.02, .02], 1400, .497),
            ("沒有相關，但勝負場數還太少 → 不能確定", 25000, 25, [-.01, .01], [-.02, .02], [-.02, .02], 100, .497)):
        v, why = sc.judge(pairs, days, {"own": own, "net": net, "dnet": dnet}, wn, wh)
        judge.append({"note": note, "pairs": pairs, "days": days, "own": own, "net": net, "dnet": dnet, "win_games": wn, "win_hit": wh, "verdict": v, "reason": why})
    dump("selfcheck.json", {"tolerance": 1e-6, "note": "對照組與區間用到亂數，不列入核對；判定規則用 judge 的案例核對", "judge": judge, "games": [[g["gid"], g["t"], int(g["win0"]), g["players"], g["x32"]] for g in games[:900]], "expected": keep})


if __name__ == "__main__":
    main()
