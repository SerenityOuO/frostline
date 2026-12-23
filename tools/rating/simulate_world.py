# -*- coding: utf-8 -*-
"""配對世界模擬器：產生「有標準答案」的海克斯大亂鬥對戰網路，用來檢驗推估方法。

只給開發驗證用，不會進正式程式。需要 numpy（系統 Python 已有 2.4.1）。

世界規則（所有參數都是假設值，不是台服實測）：
  s_i  真實實力，朋友圈內相關 0.35
  m_i  配對系統手上的隱藏分（我們要推的就是它），每場依勝負更新
  一場 = 把同一時段排隊的人依「隊伍平均隱藏分＋配對雜訊 tol」排序後切成 10 人
  組隊 = 朋友圈成員一起排，一次開黑連打數場；活躍度為對數常態

用法：python simulate_world.py 輸出.npz --tol 0.4 --players 60000 --games 300000 --seed 1
      加 --friends 是組隊多的世界（只有 25% 單排）；--beta 改變實力對勝負的影響
"""
from __future__ import annotations
import argparse, math, random, sys, time
import numpy as np


def progress(tag, i, n, t0, last=[0.0]):
    now = time.time()
    if now - last[0] < 2 and i < n:
        return
    last[0] = now
    el = now - t0
    eta = el / max(i, 1) * (n - i)
    print(f"\r{tag} {100*i/n:5.1f}% {i}/{n} 已過 {el:4.0f}s 剩約 {eta:4.0f}s", end="\n" if i >= n else "", flush=True)


def build(n_players=60000, n_games=300000, tol=0.4, days=28, k_mm=0.08, beta=1.15, seed=1,
          party_p=(0.50, 0.25, 0.13, 0.06, 0.06), burn=True):
    """burn：先空跑同樣長的時間不記錄，讓配對分數收斂（老玩家的勝率會被配對拉回五成）。"""
    rng = np.random.default_rng(seed)
    pr = random.Random(seed)
    # 朋友圈：大小 1~8，圈內實力相關 0.35
    circle = np.empty(n_players, np.int32)
    circles = []
    i = 0
    while i < n_players:
        k = min(pr.choice((1, 2, 3, 3, 4, 4, 5, 5, 6, 8)), n_players - i)
        circles.append(list(range(i, i + k)))
        circle[i:i + k] = len(circles) - 1
        i += k
    r = 0.35
    s = math.sqrt(r) * rng.standard_normal(len(circles))[circle] + math.sqrt(1 - r) * rng.standard_normal(n_players)
    m = (0.85 * s + 0.35 * rng.standard_normal(n_players)).astype(float)
    act = np.exp(1.0 * rng.standard_normal(n_players))
    cum = np.cumsum(act / act.sum())

    slots = days * 72
    hour = (np.arange(slots) % 72) / 3.0
    inten = 0.25 + 0.75 * np.clip(np.sin((hour - 9) / 24 * 2 * math.pi - 0.5) * 0.5 + 0.5, 0, 1) ** 1.5
    # 平均一次上線 4 場、平均隊伍人數
    mean_size = sum((k + 1) * p for k, p in enumerate(party_p))
    n_sess = int(n_games * 10 / (mean_size * 0.93 * 4.0) * 1.02)
    per_slot = rng.poisson(n_sess * inten / inten.sum())
    skip = slots if burn else 0
    if burn:
        per_slot = np.concatenate([rng.poisson(n_sess * inten / inten.sum()), per_slot])

    P = np.empty((n_games + 2000, 10), np.int32)
    U = np.empty((n_games + 2000, 10), np.int32)
    M = np.empty((n_games + 2000, 10), np.float32)
    W = np.empty(n_games + 2000, np.int8)
    T = np.empty(n_games + 2000, np.int32)
    g = 0
    busy = np.zeros(n_players, bool)
    active = []          # [成員, 剩幾場, 隊伍編號]
    uid = 0
    ml = m.tolist()
    sl = s.tolist()
    t0 = time.time()
    psum = np.cumsum(party_p)
    for t in range(slots + skip):
        # 新上線
        k = int(per_slot[t])
        if k:
            lead = np.searchsorted(cum, rng.random(k))
            sizes = np.searchsorted(psum, rng.random(k)) + 1
            length = rng.geometric(1 / 4.0, k)
            for a, z, L in zip(lead.tolist(), sizes.tolist(), length.tolist()):
                a = min(a, n_players - 1)
                if busy[a]:
                    continue
                mem = [a]
                if z > 1:
                    fr = [f for f in circles[circle[a]] if f != a and not busy[f]]
                    pr.shuffle(fr)
                    mem += fr[:z - 1]
                for f in mem:
                    busy[f] = True
                uid += 1
                active.append([mem, min(L, 15), uid])
        if len(active) < 12:
            continue
        # 排隊排序
        keys = [sum(ml[p] for p in a[0]) / len(a[0]) for a in active]
        noise = (tol * rng.standard_normal(len(active))).tolist()
        order = sorted(range(len(active)), key=lambda i: keys[i] + noise[i])
        pend = [active[i] for i in order]
        used = [False] * len(pend)
        i0 = 0
        n = len(pend)
        while i0 < n:
            if used[i0]:
                i0 += 1
                continue
            A, B, ua, ub, ma, mb, taken = [], [], [], [], 0.0, 0.0, []
            j = i0
            while j < n and j < i0 + 40 and len(A) + len(B) < 10:
                if not used[j]:
                    mem, _, u = pend[j]
                    z = len(mem)
                    mm = sum(ml[p] for p in mem)
                    fa, fb = len(A) + z <= 5, len(B) + z <= 5
                    if fa or fb:
                        # 放進目前總分較低且放得下的那隊
                        if fa and (not fb or ma / max(len(A), 1) * 5 <= mb / max(len(B), 1) * 5 if len(A) == len(B) else (fa and (not fb or len(A) < len(B)))):
                            A += mem; ua += [u] * z; ma += mm
                        else:
                            B += mem; ub += [u] * z; mb += mm
                        taken.append(j)
                j += 1
            if len(A) + len(B) < 10:
                used[i0] = True      # 湊不滿：這一輪沒排到
                i0 += 1
                continue
            for q in taken:
                used[q] = True
            if pr.random() < 0.5:
                A, B, ua, ub = B, A, ub, ua
            da = sum(sl[p] for p in A) / 5 - sum(sl[p] for p in B) / 5
            win = pr.random() < 1 / (1 + math.exp(-(beta * da + 0.09)))
            dm = sum(ml[p] for p in A) / 5 - sum(ml[p] for p in B) / 5
            e = 1 / (1 + math.exp(-beta * dm))
            if t >= skip and g < len(P):
                P[g] = A + B; U[g] = ua + ub
                M[g] = [ml[p] for p in A + B]
                W[g] = win; T[g] = t - skip
                g += 1
            d = k_mm * ((1.0 if win else 0.0) - e)
            for p in A: ml[p] += d
            for p in B: ml[p] -= d
        nxt = []
        for a in active:
            a[1] -= 1
            if a[1] <= 0:
                for f in a[0]:
                    busy[f] = False
            else:
                nxt.append(a)
        active = nxt
        progress("模擬配對", t + 1, slots + skip, t0)
    return dict(P=P[:g], U=U[:g], M=M[:g], W=W[:g], T=T[:g], s=s.astype(np.float32),
                m_end=np.array(ml, np.float32), circle=circle, tol=np.array(tol))


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("out")
    ap.add_argument("--tol", type=float, default=0.4)
    ap.add_argument("--players", type=int, default=60000)
    ap.add_argument("--games", type=int, default=300000)
    ap.add_argument("--seed", type=int, default=1)
    ap.add_argument("--beta", type=float, default=1.15)
    ap.add_argument("--friends", action="store_true")
    a = ap.parse_args()
    more = {"party_p": (0.25, 0.30, 0.20, 0.10, 0.15)} if a.friends else {}
    d = build(a.players, a.games, a.tol, beta=a.beta, seed=a.seed, **more)
    np.savez(a.out, **d)
    M = d["M"].astype(float)
    sd = M.std()
    lob = M.mean(1)
    _, c = np.unique(d["P"], return_counts=True)
    print(f"場數 {len(M)}、出場玩家 {len(c)}、每人場數中位 {np.median(c):.0f}")
    print(f"m 標準差 {sd:.3f}；同場內標準差/整體 {np.sqrt(((M-lob[:,None])**2).mean())/sd:.3f}；勝負藍方 {d['W'].mean():.3f}")
