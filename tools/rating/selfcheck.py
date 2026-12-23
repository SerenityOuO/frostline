# -*- coding: utf-8 -*-
"""推估隱藏分的「不需要標準答案」自我檢驗（只用標準函式庫）。

想法：如果分數真的抓到配對系統在用的東西，那麼剛好同場、但沒有一起組隊的兩個人，
各自用「排除共同對局」的其他場算出來的分數，應該會正相關；
隨便抓同一時間、不同場的兩個人（對照組）則不應該有同樣強的相關。
這個相關分不出「分數對」和「分數剛好顛倒」，所以另外用「分數高的一隊有沒有比較常贏」確認方向。

輸入 JSON：{"games":[{"gid":數字或字串,"t":開始時間(分鐘),"ver":"16.24"(可省略),
            "players":[10 個匿名編號，前 5 同隊], "win0":前 5 人是否獲勝, "x":[10 個選擇分數]}]}
用法：python selfcheck.py 對局.json            → 印結論
      python selfcheck.py 對局.json --out r.json → 另存數值與建議參數
"""
from __future__ import annotations
import argparse, json, math, random, sys, time

MIN_GAMES = 4          # 一個人至少要有幾場「其他對局」才拿來算
BOOT = 300
MIN_PAIRS, MIN_BLOCKS = 200, 8
# 判「不通過」要更謹慎：配對很鬆時，有效的分數在同場陌生人之間也幾乎沒有相關，不能只看這一項
FAIL_BELOW, FAIL_MIN_PAIRS = 0.03, 3000   # 差距上限低於 0.03、樣本夠多，
WIN_BELOW, WIN_MIN = 0.53, 300            # 而且勝向命中率的上限也低於 0.53；勝向至少 300 場才拿來下結論


def progress(tag, i, n, t0, state=[0.0]):
    now = time.time()
    if now - state[0] < 1.0 and i < n:
        return
    state[0] = now
    el = now - t0
    print(f"\r{tag} {100*i/max(n,1):5.1f}%（{i}/{n}）已過 {el:.0f} 秒，剩約 {el/max(i,1)*(n-i):.0f} 秒   ", end="\n" if i >= n else "", file=sys.stderr, flush=True)


def corr_from(m):
    n, sx, sy, sxx, syy, sxy = m
    if n < 3:
        return float("nan")
    vx, vy = sxx - sx * sx / n, syy - sy * sy / n
    return (sxy - sx * sy / n) / math.sqrt(vx * vy) if vx > 0 and vy > 0 else float("nan")


def push(d, block, x, y):
    # 對稱化：兩個人沒有先後之分
    m = d.setdefault(block, [0, 0.0, 0.0, 0.0, 0.0, 0.0])
    for a, b in ((x, y), (y, x)):
        m[0] += 1; m[1] += a; m[2] += b; m[3] += a * a; m[4] += b * b; m[5] += a * b


def total(ms):
    return [sum(m[i] for m in ms) for i in range(6)]


def quantile(v, q):
    v = sorted(v)
    return v[min(len(v) - 1, max(0, int(round(q * (len(v) - 1)))))]


def judge(pairs, days, ci, win_games, win_hit):
    """依統計量下結論（純函式，C# 版用 selfcheck.json 的 judge 案例核對）。回傳 (結論, 原因)。"""
    if pairs < MIN_PAIRS or days < MIN_BLOCKS:
        return "資料不夠", f"需要至少 {MIN_PAIRS} 對、跨 {MIN_BLOCKS} 天；目前 {pairs} 對、{days} 天"
    h, se = (win_hit, 0.5 / math.sqrt(win_games)) if win_games else (0.5, 9.0)
    if win_games >= WIN_MIN and h + 1.96 * se < 0.5:
        return "不通過", "分數高的一隊反而明顯較常輸，高低可能顛倒"
    if ci["net"][0] > 0 and ci["dnet"][0] > 0 and ci["own"][0] > 0 and h + se >= 0.5:
        return "通過", "同場陌生人的分數正相關，明顯高於同時段對照組，而且勝負方向沒有相反"
    if win_games >= WIN_MIN and h - 2.58 * se > 0.5:
        return "通過", "分數高的一隊明顯較常贏"
    if ci["dnet"][1] < FAIL_BELOW and pairs >= FAIL_MIN_PAIRS and h + 1.96 * se < WIN_BELOW:
        return "不通過", "同場陌生人的分數沒有比對照組更像，也看不出和勝負有關，選擇訊號在台服可能無效"
    return "還不能確定", "樣本還不夠分出有沒有效，再多累積一些對局"


def run(games, seed=1, quiet=False):
    rng = random.Random(seed)
    # 依版本置中：不同版本的平均風格不同，不能混在一起比
    by = {}
    for g in games:
        s = by.setdefault(g.get("ver", ""), [0, 0.0])
        s[0] += 10; s[1] += sum(g["x"])
    mean_all = sum(s[1] for s in by.values()) / max(1, sum(s[0] for s in by.values()))
    games = sorted(games, key=lambda g: g["t"])
    X = [[v - by[g.get("ver", "")][1] / by[g.get("ver", "")][0] for v in g["x"]] for g in games]
    P = [g["players"] for g in games]
    T = [g["t"] for g in games]
    idx = {}
    for i, ps in enumerate(P):
        for k, p in enumerate(ps):
            idx.setdefault(p, []).append((i, k))
    core = [p for p, l in idx.items() if len(l) >= MIN_GAMES + 1]
    corev = set(core)
    # 每位核心玩家：自己各場 x、以及「只同場過一次的陌生人」在各場的平均 x
    own, strangers, mates = {}, {}, {}
    t0 = time.time()
    cself = cego = ccross = 0.0
    wt = 0.0
    egob = {}
    for n_, p in enumerate(core):
        cnt = {}
        for i, _ in idx[p]:
            for q in P[i]:
                cnt[q] = cnt.get(q, 0) + 1
        mt = {q for q, c in cnt.items() if c >= 2 and q != p}
        mates[p] = mt
        xs, ms = {}, {}
        for i, k in idx[p]:
            o = [X[i][j] for j, q in enumerate(P[i]) if q != p and q not in mt]
            xs[i] = X[i][k]
            if len(o) >= 4:
                ms[i] = sum(o) / len(o)
        own[p], strangers[p] = xs, ms
        both = [i for i in xs if i in ms]
        n = len(both)
        if n >= MIN_GAMES:
            S = sum(xs[i] for i in both); M = sum(ms[i] for i in both)
            w = min(n, 30) - 1
            d = n * (n - 1)
            cself += w * (S * S - sum(xs[i] ** 2 for i in both)) / d
            cego += w * (M * M - sum(ms[i] ** 2 for i in both)) / d
            ccross += w * (S * M - sum(xs[i] * ms[i] for i in both)) / d
            wt += w
        if not quiet:
            progress("整理玩家", n_ + 1, len(core), t0)
    if wt == 0:
        return {"verdict": "資料不夠", "reason": "沒有任何玩家有足夠場數", "games": len(games), "core_players": len(core)}
    cself /= wt; cego /= wt; ccross /= wt
    cgame = sum(sum(x[:5]) * sum(x[5:]) / 25 for x in X) / len(X)
    vtot = sum(v * v for x in X for v in x) / (10 * len(X))

    def loo(d, p, g):
        v = d[p]
        n = len(v) - (g in v)
        return (sum(v.values()) - v.get(g, 0.0)) / n if n >= MIN_GAMES else None

    # 主檢驗：同場、不同隊（一定不是隊友組隊）或同隊但只同場過這一次的兩個人
    r_own, r_net, r_pown, r_pnet = {}, {}, {}, {}
    npair = 0
    cpair_own = [0.0, 0]
    byt = []           # (場次, 核心玩家) 依時間排序，給對照組抽樣
    for i, ps in enumerate(P):
        for p in ps:
            if p in corev:
                byt.append((i, p))
    pos = {}
    for a, (i, _) in enumerate(byt):
        pos.setdefault(i, a)
    t0 = time.time()
    for i, ps in enumerate(P):
        c = [(k, p) for k, p in enumerate(ps) if p in corev]
        block = int(T[i] // 1440)
        for a in range(len(c)):
            for b in range(a + 1, len(c)):
                p, q = c[a][1], c[b][1]
                if q in mates[p]:
                    continue
                x, y = loo(own, p, i), loo(own, q, i)
                u, v = loo(strangers, p, i), loo(strangers, q, i)
                if None in (x, y, u, v):
                    continue
                npair += 1
                push(r_own, block, x, y); push(r_net, block, u, v)
                cpair_own[0] += x * y; cpair_own[1] += 1
                # 對照：和 p 同一時段、但不同場、從沒同場過的核心玩家
                for _ in range(12):
                    j = pos[i] + rng.randint(-60, 60)
                    if 0 <= j < len(byt):
                        gj, z = byt[j]
                        if gj != i and z != p and z not in mates[p] and abs(T[gj] - T[i]) <= 180 and all(z not in P[h] for h, _ in idx[p]):
                            x2, u2 = loo(own, z, gj), loo(strangers, z, gj)
                            if x2 is not None and u2 is not None:
                                push(r_pown, block, x, x2); push(r_pnet, block, u, u2)
                                break
        if not quiet:
            progress("同場配對", i + 1, len(P), t0)
    # 勝負方向：用排除本場的分數猜哪隊贏
    hit = [0, 0.0]
    for i, g in enumerate(games):
        s = []
        for base in (0, 5):
            v = [loo(own, p, i) for p in P[i][base:base + 5] if p in corev]
            v = [z for z in v if z is not None]
            s.append(sum(v) / len(v) if len(v) >= 2 else None)
        if None not in s and s[0] != s[1]:
            hit[0] += 1; hit[1] += (s[0] > s[1]) == bool(g["win0"])
    blocks = sorted(r_own)

    def stat(d, sel):
        return corr_from(total([d[b] for b in sel if b in d])) if any(b in d for b in sel) else float("nan")
    base = {k: stat(d, blocks) for k, d in (("own", r_own), ("net", r_net), ("own0", r_pown), ("net0", r_pnet))}
    boots = {"own": [], "net": [], "down": [], "dnet": []}
    for _ in range(BOOT if len(blocks) >= 3 else 0):
        sel = [rng.choice(blocks) for _ in blocks]
        a, b, c, d = stat(r_own, sel), stat(r_net, sel), stat(r_pown, sel), stat(r_pnet, sel)
        boots["own"].append(a); boots["net"].append(b); boots["down"].append(a - c); boots["dnet"].append(b - d)
    ci = {k: ([quantile([x for x in v if x == x] or [float("nan")], .025), quantile([x for x in v if x == x] or [float("nan")], .975)] if v else None) for k, v in boots.items()}
    # 由動差反推模型參數
    est = {}
    if cego > 0 and ccross > 0:
        kappa = min(0.98, max(0.2, cego / ccross))            # = rho_leaf * rho_solo
        a2v = ccross * ccross / cego                          # a^2 * Var(z)
        leaf = min(0.95, max(0.2, (cpair_own[0] / max(cpair_own[1], 1)) / a2v)) if cpair_own[1] else kappa
        est = {"signal_var": a2v, "style_gain": math.sqrt(a2v / 0.7), "style_personal": max(0.0, cself - a2v),
               "style_noise": max(1e-6, vtot - max(cself, 0.0)), "leaf_corr2": leaf,
               "lobby_corr2": min(0.95, max(0.3, kappa * kappa / leaf)), "game_noise": max(0.0, cgame - a2v * leaf)}
    verdict, why = judge(npair, len(blocks), ci, hit[0], hit[1] / hit[0] if hit[0] else None)
    return {"verdict": verdict, "reason": why, "games": len(games), "core_players": len(core), "pairs": npair, "days": len(blocks),
            "corr_same_game_own": base["own"], "corr_same_game_net": base["net"], "corr_placebo_own": base["own0"], "corr_placebo_net": base["net0"],
            "ci95": ci, "win_direction": {"games": hit[0], "hit": hit[1] / hit[0] if hit[0] else None,
                                          "se": 0.5 / math.sqrt(hit[0]) if hit[0] else None},
            "x_mean": mean_all, "suggest": est}


def report(r):
    print("自我檢驗結果：", r["verdict"], "｜", r["reason"])
    if "pairs" not in r:
        return
    f = lambda v: "無" if v is None or v != v else f"{v:+.3f}"
    c = r["ci95"]
    print(f"  對局 {r['games']} 場、可用玩家 {r['core_players']} 人、同場陌生人配對 {r['pairs']} 對、跨 {r['days']} 天")
    print(f"  同場陌生人相關（看各自的對手圈） {f(r['corr_same_game_net'])}  95% {c['net'] and [round(x,3) for x in c['net']]}；對照組 {f(r['corr_placebo_net'])}")
    print(f"  同場陌生人相關（只看各自的選擇） {f(r['corr_same_game_own'])}  95% {c['own'] and [round(x,3) for x in c['own']]}；對照組 {f(r['corr_placebo_own'])}")
    w = r["win_direction"]
    if w["games"]:
        print(f"  分數較高的一隊獲勝比例 {w['hit']:.3f} ± {1.96*w['se']:.3f}（{w['games']} 場；應該略高於 0.5）")
    if r["suggest"]:
        print("  由資料反推的參數：", {k: round(v, 4) for k, v in r["suggest"].items()})
    print(f"  本地 x 平均 {r['x_mean']:+.3f}（離 0 太遠代表台服風格和全球統計有整體落差，絕對分數不可信、相對高低仍可用）")


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("file"); ap.add_argument("--out", default=""); ap.add_argument("--quiet", action="store_true")
    a = ap.parse_args()
    d = json.load(open(a.file, encoding="utf-8"))
    r = run([g for g in d["games"] if g.get("x")], quiet=a.quiet)
    report(r)
    if a.out:
        json.dump(r, open(a.out, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
