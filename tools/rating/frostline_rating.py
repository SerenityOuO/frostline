# -*- coding: utf-8 -*-
"""霜線「推估隱藏分」參考實作（只用 Python 標準函式庫；之後照這份移植成 C#）。

核心想法：
  1. 每個人每場的英雄、海克斯、裝備、召喚師技能，換算成「像不像高分段」的分數 x（見 build_weights.py）。
  2. 配對系統會把隱藏分接近的 10 人放在同一場，所以「同場其他人的 x」也是這個人的證據。
  3. 先把每場其他人的證據彙整成「這場的水準」，再解一個小型聯合高斯（10 人＋他們的固定隊友），
     一次算完、不用反覆迭代，所以不會有迴圈放大誤差的問題。

刻度：z = 0 是全分段平均（有台服統計時是台服平均）、z 的單位是一個標準差；分數 = 1500 + 250 * z。
這不是 Riot 的隱藏分數字，名稱一律叫「推估隱藏分」。
"""
from __future__ import annotations
import math
from collections import namedtuple

# 一場對局。players 前 5 人是同一隊、後 5 人是另一隊；win0 表示前 5 人那隊是否獲勝；
# t 是開始時間（分鐘）；x 是 10 人各自的選擇分數（None 表示這場沒有可用的選擇資料）。
Game = namedtuple("Game", "gid t players win0 x")

DEFAULT = {
    # --- 選擇分數 x 的統計性質（單位：自然對數勝算） ---
    # 只有「斜率」打對折（怕台服不完全照國服高分段的方向選）；變異數是權重表直接算得出來的，不能跟著打折
    "style_gain": 0.215,       # a：z 每高 1，x 平均高多少（權重表算出 0.431，打對折）
    "style_noise": 0.61,       # v：同一人每場 x 的變異數（四項相加要等於權重表的單場變異 0.762）
    "style_personal": 0.072,   # 個人固定偏好造成的變異數（同一人每場都偏同一邊，累積再多場也消不掉）
    "game_noise": 0.036,       # 同一場 10 人共同的偏移（局長、陣容）造成的變異數
    "x_center": 0.0,           # 平常是 0：x 存檔時就已經減掉該版本的零點（build_weights.local_center）
    "x_clip": 4.0,
    # --- 配對 ---
    # 台服配對鬆緊未知。取偏鬆的值：配對其實很緊時只少一點準度，配對其實很鬆時誤差範圍才不會太樂觀
    "lobby_corr2": 0.60,       # 單排玩家（或整個小隊平均）與該場水準的相關平方
    "leaf_corr2": 0.50,        # 隨便一位參賽者（不知道有沒有組隊）與該場水準的相關平方
    "friend_corr": 0.35,       # 固定隊友之間 z 的相關
    "win_beta": 0.9,           # 全隊平均 z 差 1 時，勝算對數差多少（真值未知；模擬真值 0.5～2.0 之間都還划算）；0 = 不用勝負
    # --- 組隊判定 ---
    "party_min_same": 2,       # 至少同隊幾場
    "party_min_ratio": 0.8,    # 同隊場數 / 同場場數
    # --- 圖的大小 ---
    "max_hist": 50,            # 這 10 人每人最多用最近幾場
    "drift_var": 0.04,         # 隱藏分隨時間漂移造成的額外變異
    # --- 顯示 ---
    "scale_mean": 1500.0,
    "scale_sd": 250.0,
    "min_own_games": 5,        # 少於這個場數一律顯示資料不足
    "sd_low": 0.80, "sd_mid": 0.55, "sd_high": 0.42,
    "margin_scale": 1.25,      # 畫面上的誤差再放寬多少（公式只算抽樣誤差，沒算「參數猜錯」）；通過自我檢驗後也不要拿掉
}

# 權重只有「英雄排行＋海克斯排行」4 個檔案時改用這組（16.24、台服每場 4.09 個海克斯算出來的）。
# 每次換版本要用 build_weights.rankings_config 重算，不要沿用這裡的數字。
RANKINGS_ONLY = {"style_gain": 0.0626, "style_noise": 0.1771, "style_personal": 0.0208, "game_noise": 0.0104}


# ---------------------------------------------------------------- 組隊判定
def pair_key(a, b):
    return (a, b) if a < b else (b, a)


def count_pairs(games, wanted):
    """算 wanted 裡每一對玩家同隊、對戰各幾場。games 不可重複。"""
    same, opp = {}, {}
    for g in games:
        pos = [(p, k < 5) for k, p in enumerate(g.players) if p in wanted]
        n = len(pos)
        for i in range(n):
            for j in range(i + 1, n):
                d = same if pos[i][1] == pos[j][1] else opp
                k = pair_key(pos[i][0], pos[j][0])
                d[k] = d.get(k, 0) + 1
    return same, opp


def parties_of(players, same, opp, cfg, include_self):
    """把一場的 10 人分成小隊。回傳 [(成員 tuple), ...]，單排是 1 人小隊。

    include_self=1：這場本身已經算在 same 裡（歷史對局），門檻要多 1 場。
    include_self=0：現在這場還沒算進去。
    """
    need = cfg["party_min_same"] + include_self
    out = []
    for base in (0, 5):
        team = players[base:base + 5]
        root = list(range(len(team)))

        def find(i):
            while root[i] != i:
                i = root[i]
            return i
        for i in range(len(team)):
            for j in range(i + 1, len(team)):
                k = pair_key(team[i], team[j])
                s = same.get(k, 0)
                if s >= need and s >= cfg["party_min_ratio"] * (s + opp.get(k, 0)):
                    a, b = find(i), find(j)
                    if a != b:
                        root[max(a, b)] = min(a, b)
        grp = {}
        for i in range(len(team)):
            grp.setdefault(find(i), []).append(team[i])
        for r in sorted(grp):
            out.append(tuple(sorted(grp[r])))
    return out


# ---------------------------------------------------------------- 高斯訊息
def through(prec, info, c2, c):
    """把一端的證據（精度 prec、資訊 info；事前分布固定 N(0,1)）經過相關係數 c 的邊傳到另一端。"""
    s = 1.0 / (1.0 + prec)
    d = c2 * s + 1.0 - c2
    return 1.0 / d - 1.0, c * info * s / d


def style_evidence(n, total, cfg):
    """某人 n 場 x 的總和 → 對 z 的證據（精度, 資訊）。個人固定偏好讓精度有上限。"""
    if n <= 0:
        return 0.0, 0.0
    a = cfg["style_gain"]
    if a <= 0.0:
        return 0.0, 0.0
    var = cfg["style_personal"] + cfg["style_noise"] / n
    return a * a / var, a * (total / n - cfg["x_center"]) / var


def party_corr2(k, cfg):
    """k 人小隊：單一成員 z 與全隊平均的相關平方。"""
    r = cfg["friend_corr"]
    return (1.0 + (k - 1) * r) / k


# ---------------------------------------------------------------- 小型線性代數
def cholesky_inverse(A):
    """對稱正定矩陣求反矩陣（維度約 10～80，夠快）。"""
    n = len(A)
    L = [[0.0] * n for _ in range(n)]
    for i in range(n):
        Li = L[i]
        for j in range(i + 1):
            Lj = L[j]
            t = A[i][j]
            for k in range(j):
                t -= Li[k] * Lj[k]
            if i == j:
                Li[i] = math.sqrt(t if t > 1e-12 else 1e-12)
            else:
                Li[j] = t / Lj[j]
    inv = [[0.0] * n for _ in range(n)]
    for c in range(n):
        y = [0.0] * n
        for i in range(c, n):
            t = 1.0 if i == c else 0.0
            Li = L[i]
            for k in range(c, i):
                t -= Li[k] * y[k]
            y[i] = t / Li[i]
        for i in range(n - 1, -1, -1):
            t = y[i]
            for k in range(i + 1, n):
                t -= L[k][i] * inv[k][c]
            inv[i][c] = t / L[i][i]
    return inv


# ---------------------------------------------------------------- 本機資料庫（記憶體版）
class GameStore:
    """最小的資料庫介面：依時間排序的對局、玩家→對局索引、每人 x 總和。正式版用定長紀錄檔，見 docs。"""

    def __init__(self, games=(), clip=4.0):
        self.games, self.index, self.total, self.clip, self.ids = [], {}, {}, clip, set()
        for g in games:
            self.add(g)

    def add(self, g):
        """增量加入一場；重複的 gid、或有人身分不明（負數編號）的對局直接略過。"""
        if g.gid in self.ids or min(g.players) < 0:
            return False
        self.ids.add(g.gid)
        i = len(self.games)
        self.games.append(g)
        for k, p in enumerate(g.players):
            self.index.setdefault(p, []).append(i)
            if g.x is not None:
                n, s = self.total.get(p, (0, 0.0))
                self.total[p] = (n + 1, s + clamp(g.x[k], self.clip))
        return True

    def recent(self, p, n):
        """某人最近 n 場的索引，依開始時間排序（和加入順序無關，閒時補進來的舊對局不會插隊）。"""
        l = sorted(self.index.get(p, ()), key=self.when)
        return l[-n:] if len(l) > n else l

    def when(self, i):
        return (self.games[i].t, self.games[i].gid)


def clamp(v, c):
    return c if v > c else (-c if v < -c else v)


# ---------------------------------------------------------------- 主計算
def infer(lobby, store, cfg=None):
    """lobby: 現在這場的 10 個玩家編號（前 5 後 5）；已隱藏或還不知道是誰的位置填不重複的負數。
    store: GameStore（不可含現在這場）。
    回傳 (每人結果, 這場的小隊, 整場水準)。
    """
    cfg = {**DEFAULT, **(cfg or {})}
    games, index, total = store.games, store.index, store.total
    r2, l2 = cfg["lobby_corr2"], cfg["leaf_corr2"]
    r, l = math.sqrt(r2), math.sqrt(l2)
    bw = cfg["win_beta"] / 5.0
    a2 = cfg["style_gain"] ** 2
    gn = cfg["game_noise"] / (a2 * l2) if a2 > 0.0 else 0.0

    # 1) 10 人各自最近 N 場的聯集
    hist = sorted({gi for p in lobby for gi in store.recent(p, cfg["max_hist"])}, key=store.when)
    seen = {}
    for gi in hist:
        for p in games[gi].players:
            seen[p] = seen.get(p, 0) + 1
    wanted = {p for p, n in seen.items() if n >= 2} | set(lobby)
    same, opp = count_pairs([games[gi] for gi in hist], wanted)
    target = set(lobby)

    # 2) 其他參賽者的證據 → 經過「一般參賽者」的邊送到該場水準
    base = {}

    def own(p):
        e = base.get(p)
        if e is None:
            n, s = total.get(p, (0, 0.0))
            e = base[p] = style_evidence(n, s, cfg)
        return e

    core, obs = {}, []                 # core: 玩家→變數編號；obs: (成員編號, 係數, 精度, 資訊)
    for p in lobby:
        core[p] = len(core)
    links = []
    for gi in hist:
        g = games[gi]
        units = [u for u in parties_of(g.players, same, opp, cfg, 1) if any(p in target for p in u)]
        if not units:
            continue
        msg = [through(*own(p), l2, l) for p in g.players]
        aj = sum(m[0] for m in msg)
        ah = sum(m[1] for m in msg)
        for u in units:
            j, h = aj, ah
            for k, p in enumerate(g.players):
                if p in u:
                    j -= msg[k][0]
                    h -= msg[k][1]
            oj = max(j, 0.0)
            # 整場共同偏移：人再多也消不掉，所以精度要打折
            q = 1.0 / (1.0 + oj * gn)
            oj, oh = oj * q, h * q
            j, h = through(oj, oh, r2, r)
            for p in u:
                if p not in core:
                    core[p] = len(core)
            idx = [core[p] for p in u]
            if len(u) > 1:
                links.append(idx)
            obs.append((idx, 1.0 / (len(u) * math.sqrt(party_corr2(len(u), cfg))), j, h))
            if bw > 0.0:
                # 勝負：只透露「這隊人比同場其他人強多少」，每場資訊很少
                won = (g.win0 == (u[0] in g.players[:5]))
                e = l * oh / (1.0 + oj)
                obs.append((idx, 1.0, 0.25 * bw * bw, bw * ((1.0 if won else 0.0) - 0.5) + 0.25 * bw * bw * len(u) * e))

    # 3) 核心玩家的聯合高斯：事前（朋友圈內相關）＋自己的選擇＋每場水準
    n = len(core)
    comp = list(range(n))

    def find(i):
        while comp[i] != i:
            i = comp[i]
        return i
    now_units = parties_of(tuple(lobby), same, opp, cfg, 0)
    for idx in links + [[core[p] for p in u] for u in now_units if len(u) > 1]:
        a = find(idx[0])
        for q in idx[1:]:
            b = find(q)
            if a != b:
                lo, hi = (a, b) if a < b else (b, a)
                comp[hi] = lo
                a = lo
    members = {}
    for i in range(n):
        members.setdefault(find(i), []).append(i)
    fc = cfg["friend_corr"]
    A = [[0.0] * n for _ in range(n)]
    y = [0.0] * n
    for ms in members.values():
        # 同圈相關矩陣 (1-r)I + r*11^T 的反矩陣
        k = len(ms)
        if k == 1:
            A[ms[0]][ms[0]] += 1.0
            continue
        d = 1.0 / (1.0 - fc)
        o = -fc / ((1.0 - fc) * (1.0 + (k - 1) * fc))
        for i in ms:
            for j in ms:
                A[i][j] += o
            A[i][i] += d
    for p, i in core.items():
        j, h = own(p)
        A[i][i] += j
        y[i] += h

    def add(idx, w, j, h):
        for a in idx:
            for b in idx:
                A[a][b] += j * w * w
            y[a] += h * w
    for o in obs:
        add(*o)

    def solve():
        S = cholesky_inverse(A)
        return [sum(S[i][k] * y[k] for k in range(n)) for i in range(n)], S
    mu, S = solve()

    # 4) 現在這場：10 人（以小隊為單位）互相參照
    ups, sj, sh = [], 0.0, 0.0
    for u in now_units:
        idx = [core[p] for p in u]
        w = 1.0 / (len(u) * math.sqrt(party_corr2(len(u), cfg)))
        mean = w * sum(mu[i] for i in idx)
        var = w * w * sum(S[i][j] for i in idx for j in idx)
        j, h = through(max(1.0 / var - 1.0, 0.0), mean / var, r2, r)
        ups.append((idx, w, j, h))
        sj += j
        sh += h
    for idx, w, j, h in ups:
        a, b = through(max(sj - j, 0.0), sh - h, r2, r)
        add(idx, w, a, b)
    mu, S = solve()
    res = []
    for p in lobby:
        i = core[p]
        res.append({"player": p, "z": mu[i], "sd": math.sqrt(S[i][i] + cfg["drift_var"]), "own_games": len(index.get(p, ()))})
    v = 1.0 / (1.0 + sj)
    return res, now_units, {"z": sh * v * r, "sd": math.sqrt(r2 * v)}


# ---------------------------------------------------------------- 顯示用
def sufficiency(sd, own_games, cfg):
    """資料充足度：high / mid / low / none（none = 顯示「資料不足」，不給數字）。"""
    if own_games < cfg["min_own_games"] or sd > cfg["sd_low"]:
        return "none"
    if sd <= cfg["sd_high"]:
        return "high"
    if sd <= cfg["sd_mid"]:
        return "mid"
    return "low"


def pick_center(mean_x, n_games, cfg=None):
    """決定選擇分數的零點。回傳 (x_center, 模式)。

    x 存檔時已減掉台服零點，平常再用 0 就好。資料庫夠大而且本地平均離 0 還超過 1 個標準差時，
    比較可能是零點本身不準，改用本地平均當零點，介面要標示「區內相對」。
    """
    c = {**DEFAULT, **(cfg or {})}
    if n_games >= 1000 and abs(mean_x) > c["style_gain"]:
        return mean_x, "local"
    return 0.0, "global"


def local_percentile(score, scores):
    """這個分數在「本機資料庫裡充足度中以上的玩家」中的百分位（0～100）；不到 300 人回傳 None。"""
    if len(scores) < 300:
        return None
    below = sum(1 for v in scores if v < score)
    tie = sum(1 for v in scores if v == score)
    return 100.0 * (below + tie / 2.0) / len(scores)


def rate_lobby(lobby, store, cfg=None):
    """給介面用的完整輸出。"""
    c = {**DEFAULT, **(cfg or {})}
    res, parties, level = infer(lobby, store, c)
    pid = {}
    for i, u in enumerate([u for u in parties if len(u) > 1]):
        for p in u:
            pid[p] = i + 1
    out = []
    for q in res:
        suf = sufficiency(q["sd"], q["own_games"], c)
        ok = suf != "none"
        out.append({
            "player": q["player"],
            "score": round(c["scale_mean"] + c["scale_sd"] * q["z"]) if ok else None,
            "margin80": round(1.2816 * c["scale_sd"] * q["sd"] * c["margin_scale"]) if ok else None,
            "sufficiency": suf, "own_games": q["own_games"], "party": pid.get(q["player"], 0),
            "z": q["z"], "sd": q["sd"],
        })
    lvl = {"score": round(c["scale_mean"] + c["scale_sd"] * level["z"]),
           "margin80": round(1.2816 * c["scale_sd"] * level["sd"] * c["margin_scale"]), "z": level["z"], "sd": level["sd"]}
    return {"players": out, "lobby": lvl, "parties": [list(u) for u in parties if len(u) > 1]}
