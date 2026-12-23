# -*- coding: utf-8 -*-
"""把 ARAMKit 的「全分段／高分段」統計檔換算成選擇分數權重（只用標準函式庫，不連網）。

資料來源：ARAMKit（https://aramkit.com），個人非商業引用，使用時請在介面標示來源。
高分段檔案剛好是全體對局的 25%，所以「其餘 75%」＝全分段次數－高分段次數。

每個選項的權重 w = ln( 高分段選它的比例 / 其餘 75% 選它的比例 )，再減掉該英雄的平均，
讓「一般玩家玩這隻英雄」的期望值剛好是 0（裝備件數、海克斯數量不同也不會偏）。

輸入資料夾裡要有（兩種命名都認得）：
  all/champion-rankings.json、high/champion-rankings.json
  all/augment-rankings.json、high/augment-rankings.json
  all/champion-details/{英雄}.json、high/champion-details/{英雄}.json（有幾隻算幾隻）
  或把 / 換成 __ 的平面檔名。
用法：python build_weights.py 資料夾 輸出.json --version 16.24
"""
from __future__ import annotations
import argparse, json, math, os, re, sys, time

PSEUDO = 200.0         # 平滑用的虛擬樣本數，避免冷門選項出現極端權重
W_CLIP = 1.5           # 單一選項權重上限
X_CLIP = 4.0           # 單場合計上限


def load(d, rel):
    for p in (os.path.join(d, *rel.split("/")), os.path.join(d, rel.replace("/", "__"))):
        if os.path.exists(p):
            with open(p, encoding="utf-8") as f:
                return json.load(f)
    return None


def table(all_n, high_n, center=True):
    """all_n/high_n：選項→次數。回傳 (權重表, 每次選擇的資訊差 d, 變異數 v)。"""
    keys = [k for k in all_n if all_n[k] > high_n.get(k, 0) and all_n[k] > 0]
    ta = sum(all_n[k] for k in keys)
    th = sum(high_n.get(k, 0) for k in keys)
    tl = ta - th
    if not keys or th <= 0 or tl <= 0:
        return {}, 0.0, 0.0
    w = {}
    for k in keys:
        share = all_n[k] / ta
        ph = (high_n.get(k, 0) + PSEUDO * share) / (th + PSEUDO)
        pl = (all_n[k] - high_n.get(k, 0) + PSEUDO * share) / (tl + PSEUDO)
        w[k] = max(-W_CLIP, min(W_CLIP, math.log(ph / pl)))
    if center:
        mu = sum(all_n[k] / ta * w[k] for k in keys)
        w = {k: v - mu for k, v in w.items()}
    mh = sum(high_n.get(k, 0) / th * w[k] for k in keys)
    ml = sum((all_n[k] - high_n.get(k, 0)) / tl * w[k] for k in keys)
    m = sum(all_n[k] / ta * w[k] for k in keys)
    v = sum(all_n[k] / ta * w[k] ** 2 for k in keys) - m * m
    return w, mh - ml, v


def spell_key(ids):
    return "-".join(str(i) for i in sorted(ids))


def counts(rows, key=lambda r: r["id"]):
    out = {}
    for r in rows:
        out[str(key(r))] = out.get(str(key(r)), 0) + r["sampleCount"]
    return out


def champion_tables(a, h):
    """一隻英雄的全分段／高分段明細 → 權重與訊號強度。"""
    n = a["champion"]["stats"]["sampleCount"]
    sp = lambda r: spell_key(s["id"] for s in r["spells"])
    out, d, v = {}, 0.0, 0.0
    for name, ra, rh, per_game in (
            ("spell", counts(a["summoners"], sp), counts(h["summoners"], sp), 1.0),
            ("augment", counts(a["augments"]["all"]), counts(h["augments"]["all"]), None),
            ("item", counts(a["items"]["filtered"]["all"]), counts(h["items"]["filtered"]["all"]), None)):
        w, dd, vv = table(ra, rh)
        k = per_game if per_game is not None else sum(ra.values()) / n
        out[name] = {i: round(x, 4) for i, x in w.items()}
        d += k * dd
        v += k * vv
    return out, d, v


def build(folder, version=""):
    ca, ch = load(folder, "all/champion-rankings.json"), load(folder, "high/champion-rankings.json")
    if not ca or not ch:
        raise SystemExit("缺少 champion-rankings.json（全分段與高分段都要）")
    wc, dc, vc = table(counts(ca["rows"]), counts(ch["rows"]))
    ga, gh = load(folder, "all/augment-rankings.json"), load(folder, "high/augment-rankings.json")
    wg, dg, vg = table(counts(ga["all"]), counts(gh["all"])) if ga and gh else ({}, 0.0, 0.0)
    res = {"schema": 1, "version": version, "source": "ARAMKit https://aramkit.com",
           "w_clip": W_CLIP, "x_clip": X_CLIP,
           "champion": {k: round(v, 4) for k, v in wc.items()},
           "global_augment": {k: round(v, 4) for k, v in wg.items()}, "detail": {},
           # 排行檔模式的 [高分段與其餘 75% 的平均差, 變異數]：選角一次、海克斯每選一個
           "rankings_signal": {"champion": [round(dc, 5), round(vc, 5)], "augment_each": [round(dg, 5), round(vg, 5)]}}
    share = {str(r["id"]): r["pickRate"] for r in ca["rows"]}
    ds = vs = sw = 0.0
    ids = list(share)
    t0 = time.time()
    for i, c in enumerate(ids):
        a, h = load(folder, f"all/champion-details/{c}.json"), load(folder, f"high/champion-details/{c}.json")
        if a and h:
            res["detail"][c], d, v = champion_tables(a, h)
            ds += share[c] * d; vs += share[c] * v; sw += share[c]
        if (i + 1) % 20 == 0 or i + 1 == len(ids):
            el = time.time() - t0
            print(f"\r換算英雄 {i+1}/{len(ids)}，已過 {el:.1f} 秒，剩約 {el/(i+1)*(len(ids)-i-1):.1f} 秒", end="", file=sys.stderr)
    print(file=sys.stderr)
    if sw:
        res["signal"] = {"champion_only": [round(dc, 5), round(vc, 5)], "with_detail": [round(dc + ds / sw, 5), round(vc + vs / sw, 5)],
                         "champions_with_detail": len(res["detail"]), "note": "[高分段與其餘 75% 的平均差, 單場變異數]，假設各選項彼此獨立，是上限"}
    return res


GAP = 1.6948           # 常態分布前 25% 與後 75% 的平均差（標準差單位）
KEEP = 0.5             # 國服高分段的選擇方向搬到台服還剩多少（猜測；自我檢驗通過後改用反推值）


def noise_split(gain, total_var):
    """單場變異是權重表算得出來的，不打折；扣掉水準差造成的部分後，10% 給個人習慣、5% 給同場共同偏移（猜測）。"""
    n = max(total_var - gain * gain, 0.2 * total_var)
    return {"style_gain": gain, "style_noise": 0.85 * n, "style_personal": 0.10 * n, "game_noise": 0.05 * n}


def rankings_config(weights, augments_per_game):
    """排行檔模式的參數，每個版本重算一次。augments_per_game：台服平均每人每場幾個海克斯。"""
    (dc, vc), (dg, vg) = weights["rankings_signal"]["champion"], weights["rankings_signal"]["augment_each"]
    k = augments_per_game
    return noise_split(KEEP * (dc + k * dg) / GAP, vc + k * vg)


def full_config(weights):
    """完整模式的參數（要有英雄明細）。"""
    d, v = weights["signal"]["with_detail"]
    return noise_split(KEEP * d / GAP, v)


def local_center(weights, champion_games, augment_games):
    """用台服統計（AramMeta 的英雄與增幅場次）算排行檔模式下「一般台服玩家」的平均 x。回傳 (零點, 每人每場海克斯數)。

    算出來後放進 weights["x_center"]，score() 會先減掉。不做這一步，所有台服玩家的分數會一起偏移
    （16.24 實測約少八十分）；零點每個版本不同，所以要在存檔前減，不能等到推估時才減。
    """
    def mean(w, c):
        s = sum(c.values())
        return sum(n * w.get(str(k), 0.0) for k, n in c.items()) / s if s else 0.0
    k = sum(augment_games.values()) / max(1, sum(champion_games.values()))
    return mean(weights["champion"], champion_games) + k * mean(weights["global_augment"], augment_games), k


def score(weights, champion, spells, augments, items):
    """一位玩家一場的選擇分數 x。沒有英雄明細時只用選角＋全域海克斯，不用裝備（沒置中會把英雄差異當成實力）。"""
    c = str(champion)
    x = weights["champion"].get(c, 0.0)
    d = weights["detail"].get(c)
    if d is None:
        x += sum(weights["global_augment"].get(str(a), 0.0) for a in augments if a)
    else:
        x += d["spell"].get(spell_key(spells), 0.0)
        x += sum(d["augment"].get(str(a), 0.0) for a in augments if a)
        x += sum(d["item"].get(str(i), 0.0) for i in items if i)
    x -= weights.get("x_center", 0.0)
    c = weights["x_clip"]
    return c if x > c else (-c if x < -c else x)


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("folder"); ap.add_argument("out"); ap.add_argument("--version", default="")
    a = ap.parse_args()
    r = build(a.folder, a.version)
    with open(a.out, "w", encoding="utf-8") as f:
        json.dump(r, f, ensure_ascii=False, separators=(",", ":"))
    print("已輸出", a.out, "英雄明細", len(r["detail"]), "隻；訊號", r.get("signal"))
