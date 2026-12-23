# -*- coding: utf-8 -*-
"""用模擬世界比較各種方法（開發驗證用，需要 numpy）。

選擇分數 x 的尺度照權重表算出來的值：單場變異固定，只有「和隱藏分的斜率」乘上 --keep（台服還剩多少）。
用法：python evaluate.py 世界.npz --mode cold --n 20 --table rank --keep 0.5 --lobbies 200 --default_cfg
      python evaluate.py 世界.npz --mode db --db 5000 ...
"""
from __future__ import annotations
import argparse, collections, json, math, os, sys, time
import numpy as np
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import frostline_rating as fr

GAP = 1.6948        # 常態分布前 25% 與後 75% 的平均差（標準差單位）
# 權重表實測（16.24）：(z 每高 1，x 高多少；單場變異)。rank 用台服每人每場 4.09 個海克斯
TABLES = {"full": (0.731 / GAP, 0.762), "rank": (0.212 / GAP, 0.212)}


def rank(x):
    x = np.asarray(x, float)
    o = np.argsort(x, kind="stable")
    r = np.empty(len(x)); r[o] = np.arange(len(x))
    # 同分取平均名次
    s = x[o]
    i = 0
    while i < len(s):
        j = i
        while j + 1 < len(s) and s[j + 1] == s[i]:
            j += 1
        if j > i:
            r[o[i:j + 1]] = (i + j) / 2
        i = j + 1
    return r


def spearman(a, b):
    a, b = rank(a), rank(b)
    if a.std() == 0 or b.std() == 0:
        return 0.0
    return float(np.corrcoef(a, b)[0, 1])


class World:
    def __init__(self, path, table="rank", keep=0.5, personal=0.1, seed=11, bias=0.0, gamenoise=0.05):
        w = np.load(path)
        self.P, self.U, self.W, self.T = w["P"], w["U"], w["W"], w["T"]
        M = w["M"].astype(float)
        self.mu, self.sdm = M.mean(), M.std()
        self.Z = (M - self.mu) / self.sdm            # 標準答案：當場的隱藏分（標準化）
        s = w["s"].astype(float)[self.P]
        # 風格跟真實實力走；斜率校正成對 z 的平均斜率
        slope = float(((s - s.mean()) * self.Z).mean())
        rng = np.random.default_rng(seed)
        gain, total = TABLES[table]
        self.a = gain * keep
        # 單場變異是量得到的，不隨 keep 縮小；personal／gamenoise 是雜訊裡個人固定偏好、同場共同偏移的比例
        noise = max(total - self.a ** 2 * float(((s - s.mean()) / slope).var()), 0.2 * total)
        self.vu = personal * noise; self.vg = gamenoise * noise; self.v = noise - self.vu - self.vg
        u = rng.standard_normal(len(w["s"])) * math.sqrt(self.vu)
        self.X = (self.a * (s - s.mean()) / slope + u[self.P] + math.sqrt(self.v) * rng.standard_normal(self.P.shape)
                  + math.sqrt(self.vg) * rng.standard_normal((len(self.P), 1)) + bias).astype(np.float32)
        n = len(w["s"])
        flat = self.P.ravel()
        o = np.argsort(flat, kind="stable")
        c = np.bincount(flat, minlength=n)
        self.ptr = np.concatenate([[0], np.cumsum(c)])
        self.gi = (o // 10).astype(np.int32)

    def hist(self, p, g, n):
        a = self.gi[self.ptr[p]:self.ptr[p + 1]]
        k = np.searchsorted(a, g)
        return a[max(0, k - n):k]

    def games(self, ids):
        P, W, T, X = self.P, self.W, self.T, self.X
        return [fr.Game(int(g), int(T[g]) * 20, P[g].tolist(), bool(W[g]), X[g].tolist()) for g in ids]

    def cfg(self, **k):
        return {"style_gain": self.a, "style_noise": self.v, "style_personal": self.vu, "game_noise": self.vg, **k}


# ------------------------------------------------ 比較用的其他方法
def m_winrate(lob, gs):
    w, n = collections.Counter(), collections.Counter()
    for g in gs:
        for k, p in enumerate(g.players):
            n[p] += 1; w[p] += (k < 5) == g.win0
    return [(w[p] + 5) / (n[p] + 10) for p in lob]


def m_elo(lob, gs):
    r, n = {}, collections.Counter()
    for g in sorted(gs, key=lambda g: g.t):
        A, B = g.players[:5], g.players[5:]
        ra = sum(r.get(p, 1500.) for p in A) / 5; rb = sum(r.get(p, 1500.) for p in B) / 5
        e = 1 / (1 + 10 ** ((rb - ra) / 400)); d = (1. if g.win0 else 0.) - e
        for p in g.players: n[p] += 1
        for p in A: r[p] = r.get(p, 1500.) + (32 if n[p] <= 10 else 16) * d
        for p in B: r[p] = r.get(p, 1500.) - (32 if n[p] <= 10 else 16) * d
    return [r.get(p, 1500.) for p in lob]


def spectral(gs, iters=150, min_deg=1):
    """參考專案的譜分解：回傳 玩家→第二特徵向量分量（正負號不定）。"""
    ids = {}
    E = np.array([[ids.setdefault(p, len(ids)) for p in g.players] for g in gs])
    n = len(ids)
    deg = np.bincount(E.ravel(), minlength=n).astype(float)
    ds = np.sqrt(deg)
    v = np.random.default_rng(3).uniform(-1, 1, n)
    for _ in range(iters):
        u = v / ds
        w = u[E].mean(1)
        y = np.bincount(E.ravel(), weights=np.repeat(w, 10), minlength=n) / ds
        y -= (y @ ds) / (ds @ ds) * ds
        nv = np.linalg.norm(y)
        if nv < 1e-12: break
        v = y / nv
    return {p: v[i] / ds[i] for p, i in ids.items()}


def m_own(lob, gs, cfg):
    s, n = collections.Counter(), collections.Counter()
    for g in gs:
        for k, p in enumerate(g.players): s[p] += g.x[k]; n[p] += 1
    out = []
    for p in lob:
        j, h = fr.style_evidence(n[p], s[p], {**fr.DEFAULT, **cfg}); out.append(h / (1 + j))
    return out


def run(w, mode, n_hist, db_size, n_lob, cfg, seed=5, users=6, methods=("win", "elo", "spec", "own", "fuse"), verbose=True):
    rng = np.random.default_rng(seed)
    G = len(w.P)
    est = collections.defaultdict(list); tru = []; own = []; sd = []; lob_id = []; lvl_e, lvl_t = [], []; tt = []; ng = []
    pairs_ok = collections.defaultdict(lambda: [0, 0]); wl = collections.defaultdict(list); party_ok = [0, 0, 0]
    spec_rho = []
    if mode == "cold":
        plan = [(None, rng.choice(np.arange(int(G * .6), G), n_lob, replace=False))]
    else:
        plan = []
        # 每位使用者用自己的對局慢慢累積資料庫，再拿後面沒看過的對局測試
        c = np.bincount(w.P.ravel()); need = max(10, int(db_size / (n_hist * 9)) + 10)
        cand = np.flatnonzero(c >= min(need, np.sort(c)[-300]))
        for u in rng.choice(cand, users, replace=False):
            ug = w.gi[w.ptr[u]:w.ptr[u + 1]]
            ids = set(); k = 0
            # 使用者自己的場數不夠時，用固定閒時補資料的方式從已看過的人往外補
            for k, g in enumerate(ug[:-8]):
                for p in w.P[g]: ids.update(w.hist(p, g, n_hist).tolist())
                ids.add(int(g))
                if len(ids) >= db_size: break
            last = int(ug[k])
            fr_ = list(ids); qi = 0
            seenp = set()
            while len(ids) < db_size and qi < len(fr_):
                for p in w.P[fr_[qi]]:
                    if p in seenp: continue
                    seenp.add(p)
                    for h in w.hist(p, last + 1, n_hist).tolist():
                        if h not in ids: ids.add(h); fr_.append(h)
                qi += 1
            db = np.array(sorted(ids)[:]); fut = ug[ug > last]
            if len(fut) == 0: continue
            plan.append((db, fut[:max(1, n_lob // users)]))
    t0 = time.time(); total = sum(len(x[1]) for x in plan); done = 0
    for db, tests in plan:
        dbs = set(db.tolist()) if db is not None else set()
        store = None
        for g in tests:
            lob = w.P[g].tolist()
            ids = set()
            for p in lob: ids.update(w.hist(p, g, n_hist).tolist())
            if db is not None:
                # 資料庫只在每位使用者第一次時建好，之後把這場 10 人的新對局增量加進去
                if store is None: store = fr.GameStore(w.games(sorted(dbs)))
                for x in w.games(sorted(ids - dbs)): store.add(x)
                dbs |= ids; gm = store.games
            else:
                store = fr.GameStore(w.games(sorted(ids))); gm = store.games
            z = w.Z[g]
            tru += z.tolist(); lob_id += [len(lvl_t)] * 10
            ng.append(len(gm))
            E = {}
            if "win" in methods: E["只看勝率"] = m_winrate(lob, gm)
            if "elo" in methods: E["純 Elo"] = m_elo(lob, gm)
            if "spec" in methods:
                v = spectral(gm, 100)
                e = np.array([v.get(p, 0.) for p in lob])
                # 對譜分解放水：用標準答案幫它決定正負號（整個網路一次）
                allp = [(v[p], w.Z[x.gid][k]) for x in gm[-400:] for k, p in enumerate(x.players)]
                rr = spearman(*zip(*allp)); spec_rho.append(abs(rr))
                E["譜分解(正負號作弊)"] = (e * np.sign(rr) * 1000).tolist()
            if "own" in methods: E["只看自己選擇"] = m_own(lob, gm, cfg)
            if "fuse" in methods:
                t1 = time.perf_counter(); r, pt, lv = fr.infer(lob, store, cfg); tt.append(time.perf_counter() - t1)
                E["融合法"] = [q["z"] for q in r]; sd += [q["sd"] for q in r]; own += [q["own_games"] for q in r]
                lvl_e.append(lv["z"])
            lvl_t.append(z.mean())
            for k, e in E.items():
                est[k] += list(e); wl[k].append(spearman(e, z))
                for i in range(10):
                    for j in range(i + 1, 10):
                        if abs(z[i] - z[j]) > 1.0:
                            pairs_ok[k][1] += 1; pairs_ok[k][0] += .5 if e[i] == e[j] else float((e[i] > e[j]) == (z[i] > z[j]))
            done += 1
            if verbose and sys.stdout.isatty(): print(f"\r{done}/{total} 已過 {time.time()-t0:.0f}s", end="")
    tru = np.array(tru); out = {}
    for k, e in est.items():
        e = np.array(e, float)
        b = np.polyfit(e, tru, 1) if e.std() > 0 else (0, tru.mean())
        out[k] = dict(slope=float(b[0]), rho=spearman(e, tru), rmse_cal=float(np.sqrt(np.mean((np.polyval(b, e) - tru) ** 2))), rho_in=float(np.mean(wl[k])),
                      pair1=pairs_ok[k][0] / max(pairs_ok[k][1], 1))
    if sd:
        sd = np.array(sd); e = np.array(est["融合法"]); err = np.abs(e - tru)
        out["融合法"].update(rmse=float(np.sqrt(np.mean((e - tru) ** 2))), cover80=float((err < 1.2816 * sd).mean()), cover95=float((err < 1.96 * sd).mean()), sd=float(sd.mean()), bias=float((e - tru).mean()),
                          lvl_rho=spearman(lvl_e, lvl_t), lvl_rmse=float(np.sqrt(np.mean((np.array(lvl_e) - np.array(lvl_t)) ** 2))))
        bins = {}
        c = {**fr.DEFAULT, **cfg}
        lab = np.array([fr.sufficiency(a, b, c) for a, b in zip(sd, own)])
        for q in ("high", "mid", "low", "none"):
            s = lab == q
            if s.sum() > 5: bins[q] = dict(share=float(s.mean()), rmse=float(np.sqrt(np.mean((e[s] - tru[s]) ** 2))))
        out["_充足度"] = bins; out["_毫秒(Python)"] = 1000 * float(np.mean(tt)); out["_可用場數"] = float(np.mean(ng))
    out["_真值標準差"] = float(tru.std()); out["_同場內標準差"] = float(np.mean([tru[i:i + 10].std() for i in range(0, len(tru), 10)])); out["_測試場數"] = len(lvl_t)
    return out


def show(o):
    for k, v in o.items():
        if isinstance(v, dict) and "rho" in v:
            s = f"  {k:<12} 全體相關 {v['rho']:.3f}  同場10人內相關 {v['rho_in']:.3f}  差1標準差以上猜對 {v['pair1']:.3f}  校正後誤差 {v['rmse_cal']:.3f}"
            if "rmse" in v: s += f"  斜率 {v['slope']:.2f} 直接誤差 {v['rmse']:.3f} 自報誤差 {v['sd']:.3f} 80%區間命中 {v['cover80']:.3f} 95%區間命中 {v['cover95']:.3f} 偏移 {v['bias']:+.3f}｜整場水準 相關 {v['lvl_rho']:.3f} 誤差 {v['lvl_rmse']:.3f}"
            print(s)
        else: print("  ", k, v if not isinstance(v, float) else round(v, 3))


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("world"); ap.add_argument("--mode", default="cold"); ap.add_argument("--n", type=int, default=20)
    ap.add_argument("--db", type=int, default=5000); ap.add_argument("--table", default="rank", choices=list(TABLES)); ap.add_argument("--keep", type=float, default=0.5); ap.add_argument("--personal", type=float, default=0.1)
    ap.add_argument("--lobbies", type=int, default=200); ap.add_argument("--cfg", default="{}"); ap.add_argument("--methods", default="win,elo,spec,own,fuse"); ap.add_argument("--users", type=int, default=6)
    ap.add_argument("--json", default=""); ap.add_argument("--gamenoise", type=float, default=0.05); ap.add_argument("--bias", type=float, default=0.0); ap.add_argument("--default_cfg", action="store_true", help="不告訴演算法真正的訊號強度，改用預設參數")
    a = ap.parse_args()
    w = World(a.world, a.table, a.keep, a.personal, bias=a.bias, gamenoise=a.gamenoise)
    base = fr.RANKINGS_ONLY if a.table == "rank" else {}
    c = {**base, **json.loads(a.cfg)} if a.default_cfg else w.cfg(**json.loads(a.cfg))
    o = run(w, a.mode, a.n, a.db, a.lobbies, c, methods=a.methods.split(","), users=a.users)
    print(f"[{os.path.basename(a.world)} 模式={a.mode} 每人{a.n}場 資料庫={a.db if a.mode=='db' else '-'} 權重={a.table} 台服剩下={a.keep} 個人偏好={a.personal}]")
    show(o)
    if a.json: open(a.json, "a", encoding="utf-8").write(json.dumps({"args": vars(a), "out": o}, ensure_ascii=False) + "\n")
