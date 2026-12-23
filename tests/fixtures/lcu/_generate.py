"""產生模擬客戶端用的假資料。所有玩家名字、識別碼、對局編號與數值都是虛構的。

用法：python _generate.py    （固定亂數種子，重跑結果相同，不連網、不碰遊戲客戶端）
輸入：_skeleton.json（只有鍵名）、../aramkit/res-*.json（英雄／海克斯／裝備的公開靜態編號）
"""
import copy
import json
import random
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
AK = HERE.parent / "aramkit"
SK = json.loads((HERE / "_skeleton.json").read_text(encoding="utf-8"))
rng = random.Random(20261222)

QUEUE = 2400
VERSION = "16.24.800.0001"          # 主次版本對齊 ARAMKit 16.24，後兩段虛構
DAY = 86_400_000
NOW = 1_797_940_800_000             # 固定時間基準：2026-12-22 12:00 UTC
LIVE_GID = 9_900_000_500            # 刻意大於 int32，逼程式用 64 位元整數
BLOOM, BILGE = "mapskin_map12_bloom", "mapskin_ha_bilgewater"
MAP_VARIANTS = [[], [BLOOM], [BILGE]]


def pid(group, n):
    return f"f057c0de-{group:04d}-4000-8000-{n:012d}"


def dump(name, obj, compact=False):
    text = json.dumps(obj, ensure_ascii=False, indent=None if compact else 1,
                      separators=(",", ":") if compact else None)
    (HERE / name).write_text(text + "\n", encoding="utf-8", newline="\n")


# ---------------------------------------------------------------- 靜態編號
CH = {int(k): v for k, v in json.loads((AK / "res-champions.json").read_text(encoding="utf-8")).items()}
AUG = json.loads((AK / "res-augments.json").read_text(encoding="utf-8"))
IT = json.loads((AK / "res-items.json").read_text(encoding="utf-8"))
AUG_BY = {r: sorted(int(k) for k, v in AUG.items() if v["rarity"] == r) for r in ("silver", "gold", "prismatic")}
LEGEND = sorted(int(k) for k, v in IT.items() if v["acquisition"] == "shop" and v["priceTotal"] >= 2600 and len(k) == 4)
BOOTS = [i for i in (3006, 3009, 3020, 3047, 3111, 3158) if str(i) in IT]
CH_IDS = sorted(CH)

# ---------------------------------------------------------------- 虛構玩家
SENTINEL = "不該出現的名字"           # 隱藏玩家的哨兵字串：介面任何地方出現它＝隱私漏洞
ROSTER = [
    # n, 名字, tag, 虛構實力, 本局隊伍, 本局英雄, teamParticipantId, 等級
    (1, "霜線測試員", "FAKE1", 1500, 100, 157, 1, 412),
    (2, "雪球不長眼", "FAKE2", 1620, 100, 99, 1, 238),
    (3, "Frost Mock Playr", "FAKE3", 1380, 100, 54, 2, 87),
    (4, "假人安妮研究社", "FAKE4", 1450, 100, 1, 2, 555),
    (5, SENTINEL, "HIDE5", 1550, 100, 22, 3, 301),
    (6, "三連骰大師傅", "FAKE6", 1750, 200, 222, 4, 690),
    (7, "ゆきだるま試験", "FAKE7", 1690, 200, 412, 4, 145),
    (8, "a b", "FAKE8", 1580, 200, 17, 4, 63),
    (9, "橋上釣魚的虛構人", "FAKE9", 1420, 200, 103, 5, 274),
    (10, "剛裝好遊戲", "FAK10", 1500, 200, 86, 6, 31),
]
PLAYERS = {n: dict(n=n, puuid=pid(1, n), name=nm, tag=tg, skill=sk, team=tm, champ=cp, party=pt, lvl=lv,
                   sid=990_000_000_000 + n, icon=20 + n) for n, nm, tg, sk, tm, cp, pt, lv in ROSTER}
ME, HIDDEN = PLAYERS[1], PLAYERS[5]
EXTRAS = [dict(n=1000 + i, puuid=pid(2, i), name=f"虛構路人{i:03d}", tag="MOCK", skill=round(rng.gauss(1500, 140)),
               lvl=rng.randint(30, 700), sid=990_000_001_000 + i, icon=1 + i % 28) for i in range(1, 91)]


# ---------------------------------------------------------------- 一局的內部模型
def split(total, weights):
    s = sum(weights)
    raw = [int(total * w / s) for w in weights]
    raw[weights.index(max(weights))] += total - sum(raw)
    return raw


def scatter(total, weights):
    out = [0] * len(weights)
    for _ in range(total):
        out[rng.choices(range(len(weights)), weights)[0]] += 1
    return out


def make_game(gid, creation, mutators, blue, red, queue=QUEUE, early=False, champs=None):
    """blue/red：各 5 名玩家。勝負由兩隊虛構實力差的 Elo 期望值抽籤。"""
    champs = champs or rng.sample(CH_IDS, 10)
    diff = (sum(p["skill"] for p in red) - sum(p["skill"] for p in blue)) / 5
    blue_win = rng.random() < 1 / (1 + 10 ** (diff / 400))
    dur = rng.randint(150, 200) if early else rng.randint(780, 1620)
    mins = dur / 60
    tiers = [rng.choice(["silver", "gold", "prismatic"]) for _ in range(0 if early else 4)]
    kills = {}
    for tid, win in ((100, blue_win), (200, not blue_win)):
        rate = rng.uniform(1.9, 2.7) if win else rng.uniform(1.2, 2.2)
        kills[tid] = rng.randint(0, 3) if early else int(mins * rate)
    out = []
    for tid, team in ((100, blue), (200, red)):
        win = blue_win if tid == 100 else not blue_win
        w = [max(0.25, rng.gauss(1, 0.35) + (p["skill"] - 1500) / 900) for p in team]
        k = scatter(kills[tid], w)
        d = scatter(kills[300 - tid], [1 / x for x in w])
        dmg = split(int(mins * rng.uniform(7200, 10500)), [x * rng.uniform(0.8, 1.2) for x in w])
        taken = split(int(mins * rng.uniform(8000, 12000)), [rng.uniform(0.6, 1.6) for _ in team])
        for i, p in enumerate(team):
            main = int(dmg[i] * rng.uniform(0.72, 0.9))
            minor = int((dmg[i] - main) * 0.6)
            phys, magic = (minor, main) if rng.random() < 0.5 else (main, minor)
            gold = 1400 + int(mins * rng.uniform(720, 980)) + k[i] * 120
            n_items = 1 if early else min(6, 2 + int(mins / 5))
            items = [rng.choice(BOOTS)] + rng.sample(LEGEND, n_items - 1)
            items = (items + [0] * 6)[:6] + [0 if early else 2052]
            augs = []
            for t in tiers:                          # 同一輪全場同階級，同一人不重複
                augs.append(rng.choice([x for x in AUG_BY[t] if x not in augs]))
            out.append(dict(
                p=p, pid=len(out) + 1, team=tid, win=win, champ=champs[i if tid == 100 else 5 + i], k=k[i], d=d[i],
                a=int((kills[tid] - k[i]) * rng.uniform(0.45, 0.9)), dmg=dmg[i], phys=phys, magic=magic,
                true=dmg[i] - main - minor, taken=taken[i], mitig=int(taken[i] * rng.uniform(0.5, 1.4)),
                heal=int(mins * rng.uniform(80, 900)), allyheal=int(mins * rng.choice([0, 0, 0, 260, 520])),
                shield=int(mins * rng.choice([0, 0, 0, 180, 420])), cc=int(mins * rng.uniform(0.5, 3)), gold=gold,
                spent=int(gold * rng.uniform(0.86, 0.97)), cs=int(mins * rng.uniform(1.2, 5.5)),
                tower=0 if early else rng.randint(0, 5200), level=4 if early else 3 + min(15, int(mins * 0.95)),
                items=items, augs=augs + [0] * (6 - len(augs)), spells=rng.choice([(4, 32), (32, 4), (4, 6), (4, 7)]),
                dead=int(d[i] * rng.uniform(12, 26)), multi=min(5, 1 + k[i] // 4) if k[i] else 0,
                rerolls=rng.randint(0, 11)))
    start = creation + 19_000
    return dict(gid=gid, creation=creation, start=start, dur=dur, end=start + dur * 1000, mut=mutators, queue=queue,
                early=early, blue_win=blue_win, kills=kills, ps=out)


# ---------------------------------------------------------------- 內部模型 → SGP
COMPACT = ("puuid riotIdGameName riotIdTagline participantId teamId championId championName champLevel win kills deaths "
           "assists totalDamageDealtToChampions totalDamageTaken damageSelfMitigated totalHeal totalHealsOnTeammates "
           "totalDamageShieldedOnTeammates timeCCingOthers goldEarned totalMinionsKilled damageDealtToTurrets "
           "totalTimeSpentDead timePlayed item0 item1 item2 item3 item4 item5 item6 playerAugment1 playerAugment2 "
           "playerAugment3 playerAugment4 playerAugment5 playerAugment6 spell1Id spell2Id gameEndedInEarlySurrender "
           "gameEndedInSurrender").split()
COMPACT_CH = "killParticipation teamDamagePercentage damageTakenOnTeamPercentage damagePerMinute goldPerMinute kda".split()


def put(target, **values):
    for key, value in values.items():
        assert key in target, f"骨架沒有這個鍵：{key}"
        target[key] = value


def common_stats(g, r):
    """SGP 與 LCU 兩種格式拼法相同的數值。"""
    t = r["taken"]
    return dict(
        participantId=r["pid"], win=r["win"], kills=r["k"], deaths=r["d"], assists=r["a"], champLevel=r["level"],
        totalDamageDealtToChampions=r["dmg"], physicalDamageDealtToChampions=r["phys"],
        magicDamageDealtToChampions=r["magic"], trueDamageDealtToChampions=r["true"], totalDamageDealt=r["dmg"] * 3,
        physicalDamageDealt=r["phys"] * 3, magicDamageDealt=r["magic"] * 3, trueDamageDealt=r["true"] * 3,
        totalDamageTaken=t, physicalDamageTaken=t // 2, trueDamageTaken=t // 10, damageSelfMitigated=r["mitig"],
        totalHeal=r["heal"], timeCCingOthers=r["cc"], goldEarned=r["gold"], goldSpent=r["spent"],
        totalMinionsKilled=r["cs"], damageDealtToTurrets=r["tower"], damageDealtToObjectives=r["tower"],
        largestMultiKill=r["multi"], doubleKills=max(0, r["multi"] - 1), tripleKills=int(r["multi"] >= 3),
        quadraKills=int(r["multi"] >= 4), pentaKills=int(r["multi"] >= 5), largestKillingSpree=min(r["k"], 8),
        killingSprees=r["k"] // 5, gameEndedInEarlySurrender=g["early"], teamEarlySurrendered=g["early"] and not r["win"],
        **{f"item{i}": v for i, v in enumerate(r["items"])}, **{f"playerAugment{i + 1}": v for i, v in enumerate(r["augs"])})


def sgp_participant(g, r):
    team = [x for x in g["ps"] if x["team"] == r["team"]]
    p, mins, tk = r["p"], g["dur"] / 60, g["kills"][r["team"]]
    o = copy.deepcopy(SK["sgpParticipant"])
    o["perks"]["styles"][0]["description"], o["perks"]["styles"][1]["description"] = "primaryStyle", "subStyle"
    put(o, **common_stats(g, r))
    put(o, puuid=p["puuid"], riotIdGameName=p["name"], riotIdTagline=p["tag"], summonerName="", summonerId=p["sid"],
        summonerLevel=p["lvl"], profileIcon=p["icon"], teamId=r["team"], championId=r["champ"],
        championName=CH[r["champ"]]["riotId"], champExperience=r["level"] * 1700,
        magicDamageTaken=r["taken"] - r["taken"] // 2 - r["taken"] // 10, totalHealsOnTeammates=r["allyheal"],
        totalDamageShieldedOnTeammates=r["shield"], totalTimeCCDealt=r["cc"] * 9, damageDealtToBuildings=r["tower"],
        timePlayed=g["dur"], totalTimeSpentDead=r["dead"], spell1Id=r["spells"][0], spell2Id=r["spells"][1],
        summoner1Casts=4, summoner2Casts=9, itemsPurchased=30, consumablesPurchased=6, eligibleForProgression=True,
        individualPosition="Invalid", lane="MIDDLE", role="SOLO", teamPosition="")
    c = copy.deepcopy(SK["sgpChallenges"])
    put(c, killParticipation=(r["k"] + r["a"]) / tk if tk else 0.0,
        teamDamagePercentage=r["dmg"] / sum(x["dmg"] for x in team),
        damageTakenOnTeamPercentage=r["taken"] / sum(x["taken"] for x in team),
        damagePerMinute=r["dmg"] / mins, goldPerMinute=r["gold"] / mins, kda=(r["k"] + r["a"]) / max(1, r["d"]),
        takedowns=r["k"] + r["a"], effectiveHealAndShielding=float(r["allyheal"] + r["shield"]),
        gameLength=float(g["dur"]), deathsByEnemyChamps=r["d"], killingSprees=r["k"] // 5)
    for key in SK["sgpChallengesOptional"]:       # 真實樣本裡這三個鍵不是每人都有
        if rng.random() < 0.6:
            c.pop(key)
    m = dict(SK["sgpMissions"])
    put(m, **{"2026_S2A2_Kiwi_AugmentRerolls": r["rerolls"], "2026_S2A2_Kiwi_AugmentDamage": r["dmg"] // 12,
              "2026_S2A2_Kiwi_Takedowns": r["k"] + r["a"]})
    o["challenges"], o["missions"] = c, m
    return dict(sorted(o.items()))


def sgp_game(g, compact=False):
    parts = [sgp_participant(g, r) for r in g["ps"]]
    if compact:
        parts = [{**{k: p[k] for k in COMPACT},
                  "challenges": {k: round(p["challenges"][k], 5) for k in COMPACT_CH}} for p in parts]
    teams = []
    for tid in (100, 200):
        t = copy.deepcopy(SK["sgpTeam"])
        t["teamId"], t["win"] = tid, g["blue_win"] == (tid == 100)
        t["objectives"]["champion"] = {"first": tid == 100, "kills": g["kills"][tid]}
        if not g["early"]:
            t["objectives"]["tower"]["kills"], t["objectives"]["inhibitor"]["kills"] = (4, 1) if t["win"] else (2, 0)
        teams.append(t)
    return {"metadata": {"product": "lol", "tags": ["normal", f"q_{g['queue']}"],
                         "participants": [r["p"]["puuid"] for r in g["ps"]], "timestamp": str(g["end"]),
                         "data_version": "2", "info_type": "summary", "match_id": f"TW2_{g['gid']}", "private": False},
            "json": {"endOfGameResult": "GameComplete", "gameCreation": g["creation"], "gameDuration": g["dur"],
                     "gameEndTimestamp": g["end"], "gameId": g["gid"], "gameMode": "KIWI",
                     "gameModeMutators": g["mut"], "gameName": f"teambuilder-match-{g['gid']}",
                     "gameStartTimestamp": g["start"], "gameType": "MATCHED_GAME", "gameVersion": VERSION, "mapId": 12,
                     "participants": parts, "platformId": "TW2", "queueId": g["queue"], "seasonId": 16, "teams": teams,
                     "tournamentCode": ""}}


# ---------------------------------------------------------------- 內部模型 → LCU
def lcu_participant(g, r):
    s = copy.deepcopy(SK["lcuParticipantStats"])
    put(s, **common_stats(g, r))
    put(s, magicalDamageTaken=r["taken"] - r["taken"] // 2 - r["taken"] // 10, totalTimeCrowdControlDealt=r["cc"] * 9)
    tl = {**copy.deepcopy(SK["lcuTimeline"]), "participantId": r["pid"], "lane": "MIDDLE", "role": "SOLO"}
    return {"championId": r["champ"], "highestAchievedSeasonTier": "", "participantId": r["pid"],
            "spell1Id": r["spells"][0], "spell2Id": r["spells"][1], "stats": s, "teamId": r["team"], "timeline": tl}


def lcu_game(g, only=None):
    """only 有給 puuid 時模擬「清單」：每局只剩那一位。"""
    rows = [r for r in g["ps"] if only is None or r["p"]["puuid"] == only]
    teams = []
    for tid in (100, 200):
        t = copy.deepcopy(SK["lcuTeam"])
        t.update(teamId=tid, win="Win" if g["blue_win"] == (tid == 100) else "Fail")
        teams.append(t)
    when = datetime.fromtimestamp(g["creation"] / 1000, timezone.utc)
    ids = [{"participantId": r["pid"], "player": {**SK["lcuPlayer"], "puuid": r["p"]["puuid"], "gameName": r["p"]["name"],
            "tagLine": r["p"]["tag"], "summonerId": r["p"]["sid"], "profileIcon": r["p"]["icon"], "platformId": "TW2",
            "currentPlatformId": "TW2"}} for r in rows]
    return {"endOfGameResult": "GameComplete", "gameCreation": g["creation"],
            "gameCreationDate": when.strftime("%Y-%m-%dT%H:%M:%S.") + f"{g['creation'] % 1000:03d}Z",
            "gameDuration": g["dur"], "gameId": g["gid"], "gameMode": "KIWI", "gameModeMutators": g["mut"],
            "gameType": "MATCHED_GAME", "gameVersion": VERSION, "mapId": 12, "participantIdentities": ids,
            "participants": [lcu_participant(g, r) for r in rows], "platformId": "TW2", "queueId": g["queue"],
            "seasonId": 16, "teams": teams}


# ---------------------------------------------------------------- 近期戰績世界
def build_world():
    P = PLAYERS
    plans = [([P[1], P[2]], None)] * 12 + [([P[3], P[4]], None)] * 12 + [([P[6], P[7], P[8]], None)] * 12
    for n in (1, 2, 3, 4, 6, 7, 8):
        plans += [([P[n]], None)] * 8
    plans += [([P[9]], None)] * 20
    plans += [([P[1], P[9]], None)]                     # 碰巧同隊一次：不該被判成一起排
    plans += [([P[1]], P[3])] * 2 + [([P[3]], P[6])]    # 碰巧對面
    plans += [([P[1]], "early"), ([P[1]], "q2450")]     # 重開局、經典風：都要能被濾掉
    rng.shuffle(plans)
    plans += [([P[1], P[2]], None), ([P[1]], None), ([P[1], P[2]], None)]   # 本人最近三局，三張地圖各一
    first, step = NOW - 20 * DAY, 20 * DAY // (len(plans) + 1)
    games = []
    for i, (group, extra) in enumerate(plans):
        fill = rng.sample(EXTRAS, 9)
        mates, foes = group + fill[:5 - len(group)], fill[4:9]
        if isinstance(extra, dict):
            foes[0] = extra
        rng.shuffle(mates)
        rng.shuffle(foes)
        blue, red = (mates, foes) if rng.random() < 0.5 else (foes, mates)
        last3 = i - (len(plans) - 3)
        mut = MAP_VARIANTS[last3] if last3 >= 0 else rng.choice(MAP_VARIANTS)
        games.append(make_game(9_900_000_100 + i, first + i * step + rng.randint(0, step // 4), mut, blue, red,
                               queue=2450 if extra == "q2450" else QUEUE, early=extra == "early"))
    return games


WORLD = build_world()
LIVE = make_game(LIVE_GID, NOW, [BLOOM], [PLAYERS[n] for n in range(1, 6)], [PLAYERS[n] for n in range(6, 11)],
                 champs=[PLAYERS[n]["champ"] for n in range(1, 11)])
mine = sorted((g for g in WORLD if any(r["p"] is ME for r in g["ps"])), key=lambda g: -g["creation"])

dump("sgp-match-history.SUMMARY.full.json", {"games": [sgp_game(g) for g in mine[:3]]}, True)
lines = [json.dumps(sgp_game(g, True), ensure_ascii=False, separators=(",", ":")) for g in reversed(WORLD)]
(HERE / "sgp-world.compact.json").write_text('{"games":[\n' + ",\n".join(lines) + "\n]}\n", encoding="utf-8", newline="\n")
dump("sgp-game.TW2_9900000500.json", sgp_game(LIVE), True)
dump("sgp-match-history.empty.json", {"games": []})
dump("lcu-match-history.list.json", {"accountId": 0, "platformId": "TW2", "games": {
    "gameBeginDate": "", "gameCount": 5, "gameEndDate": "", "gameIndexBegin": 0, "gameIndexEnd": 4,
    "games": [lcu_game(g, ME["puuid"]) for g in mine[:5]]}})
dump("lcu-game.9900000500.json", lcu_game(LIVE))
dump("players.json", {
    "_說明": "虛構名冊。mockSkill 是產生勝負時用的虛構實力；每人只有約 20 局、運氣成分很大，不能拿來驗證推估準不準。partyId 是本局一起排的答案。",
    "players": [{"n": p["n"], "puuid": p["puuid"], "gameName": p["name"], "tagLine": p["tag"], "mockSkill": p["skill"],
                 "team": p["team"], "championId": p["champ"], "partyId": p["party"], "hidden": p is HIDDEN,
                 "gamesInWorld": sum(any(r["p"] is p for r in g["ps"]) for g in WORLD)} for p in PLAYERS.values()]})

# ---------------------------------------------------------------- gameflow session
QUEUE_OBJ = {
    "id": QUEUE, "mapId": 12, "name": "隨機單中：大混戰", "shortName": "隨機單中：大混戰", "description": "隨機單中：大混戰",
    "detailedDescription": "", "type": "KIWI", "gameMode": "KIWI", "assetMutator": "", "category": "PvP",
    "gameTypeConfig": {"id": 0, "name": "", "allowTrades": True, "maxAllowableBans": 0, "pickMode": "AllRandomPickStrategy",
                       "reroll": False, "teamChampionPool": False, "mainPickTimerDuration": 0, "postPickTimerDuration": 0},
    "numPlayersPerTeam": 5, "minimumParticipantListSize": 1, "maximumParticipantListSize": 5, "minLevel": 0,
    "isRanked": False, "areFreeChampionsAllowed": True, "isTeamBuilderManaged": True, "queueAvailability": "Available",
    "queueRewards": {"isChampionPointsEnabled": True, "isIpEnabled": True, "isXpEnabled": True, "partySizeIpRewards": []},
    "spectatorEnabled": True, "championsRequiredToPlay": 0, "allowablePremadeSizes": [1, 2, 3, 4, 5],
    "showPositionSelector": False, "lastToggledOffTime": 0, "lastToggledOnTime": 0, "removalFromGameAllowed": False,
    "removalFromGameDelayMinutes": 0, "isCustom": False, "isBotHonoringAllowed": False, "pickMode": "AllRandomPickStrategy"}


def flow_player(p):
    row = {"championId": p["champ"], "lastSelectedSkinIndex": 0, "profileIconId": p["icon"], "puuid": p["puuid"],
           "selectedPosition": "NONE", "selectedRole": "NONE", "summonerId": p["sid"], "summonerInternalName": "",
           "summonerName": "", "teamOwner": p["n"] in (1, 3, 5, 6, 9, 10), "teamParticipantId": p["party"],
           "nameVisibilityType": "VISIBLE", "obfuscatedPuuid": ""}
    if p is HIDDEN:
        row.update(puuid="", summonerId=0, profileIconId=0, nameVisibilityType="HIDDEN", obfuscatedPuuid=pid(9, 5))
    return row


def flow(phase, teams, running):
    rows = [flow_player(p) for p in PLAYERS.values()] if teams else []
    sel = [{"championId": r["championId"], "puuid": r["puuid"], "selectedSkinIndex": 0, "spell1Id": 4, "spell2Id": 32}
           for r in rows]
    return {"phase": phase,
            "gameData": {"gameId": LIVE_GID, "gameName": "", "isCustomGame": False, "password": "",
                         "playerChampionSelections": sel, "queue": QUEUE_OBJ, "spectatorKey": "", "spectatorsAllowed": True,
                         "teamOne": rows[:5], "teamTwo": rows[5:]},
            "gameClient": {"observerServerIp": "", "observerServerPort": 0, "running": running,
                           "serverIp": "192.0.2.10" if teams else "", "serverPort": 5100 if teams else 0, "visible": running},
            "map": {"id": 12, "name": "隨機地圖", "mapStringId": "HA", "gameMode": "KIWI", "gameModeName": "隨機單中：大混戰",
                    "gameModeShortName": "大混戰", "gameMutator": BLOOM, "isRGM": False, "description": "", "platformId": "",
                    "platformName": "", "assets": {}, "categorizedContentBundles": {}, "properties": {},
                    "perPositionRequiredSummonerSpells": {}, "perPositionDisallowedSummonerSpells": {}},
            "gameDodge": {"dodgeIds": [], "phase": "None", "state": "Invalid"}}


dump("gameflow-session.champselect.json", flow("ChampSelect", False, False))
dump("gameflow-session.loading.json", flow("GameStart", False, False))
dump("gameflow-session.inprogress.json", flow("InProgress", True, True))
dump("gameflow-session.endofgame.json", flow("EndOfGame", True, False))
dump("gameflow-phase.sequence.json", ["None", "Lobby", "Matchmaking", "ReadyCheck", "ChampSelect", "GameStart", "InProgress",
                                      "WaitingForStats", "PreEndOfGame", "EndOfGame", "Lobby"])

# ---------------------------------------------------------------- 選角
CARDS = [157, 24, 11]
used = {p["champ"] for p in PLAYERS.values()} | set(CARDS)
BENCH = [c for c in (16, 63, 45, 432) if c not in used][:3]


def cs_player(p, cell, champ):
    hid = p is HIDDEN
    return {"assignedPosition": "", "cellId": cell, "championId": champ, "championPickIntent": 0,
            "gameName": "" if hid else p["name"], "internalName": "", "isAutofilled": False, "isHumanoid": False,
            "nameVisibilityType": "HIDDEN" if hid else ("PUBLIC" if p["n"] == 4 else "VISIBLE"),
            "obfuscatedPuuid": pid(9, 5) if hid else "", "obfuscatedSummonerId": 990_000_009_005 if hid else 0,
            "pickMode": 0, "pickTurn": 0, "playerAlias": "", "playerType": "", "puuid": "" if hid else p["puuid"],
            "selectedSkinId": champ * 1000, "spell1Id": 4, "spell2Id": 32, "summonerId": 0 if hid else p["sid"],
            "tagLine": "" if hid else p["tag"], "team": 1, "wardSkinId": -1}


def champ_select(phase, picking):
    team = [cs_player(PLAYERS[n], n - 1, 0 if picking and n == 1 else PLAYERS[n]["champ"]) for n in range(1, 6)]
    actions = [[{"actorCellId": n - 1, "championId": team[n - 1]["championId"], "completed": not (picking and n == 1),
                 "id": n, "isAllyAction": True, "isInProgress": picking and n == 1, "pickTurn": 1, "type": "pick"}
                for n in range(1, 6)]]
    return {"actions": actions, "allowBattleBoost": False, "allowDuplicatePicks": False, "allowLockedEvents": False,
            "allowPlayerPickSameChampion": False, "allowRerolling": False, "allowSkinSelection": True,
            "allowSubsetChampionPicks": True, "bans": {"myTeamBans": [], "numBans": 0, "theirTeamBans": []},
            "benchChampions": [] if picking else [{"championId": c, "isPriority": False} for c in BENCH],
            "benchEnabled": True, "boostableSkinCount": 1,
            "chatDetails": {"multiUserChatId": "", "multiUserChatPassword": "", "mucJwtDto": {
                "channelClaim": "", "domain": "", "jwt": "", "targetRegion": ""}},
            "counter": 3 if picking else 9, "disallowBanningTeammateHoveredChampions": False, "gameId": LIVE_GID,
            "hasSimultaneousBans": False, "hasSimultaneousPicks": True, "id": "f057c0de-cs", "isCustomGame": False,
            "isLegacyChampSelect": False, "isSpectating": False, "localPlayerCellId": 0, "lockedEventIndex": -1,
            "myTeam": team, "pickOrderSwaps": [], "positionSwaps": [], "queueId": QUEUE, "rerollsRemaining": 0,
            "showQuitButton": False, "skipChampionSelect": False,
            # 來源說法不一（空陣列／5 格但英雄為 0），兩種都給，程式要都能處理
            "theirTeam": [] if picking else [
                {**cs_player(HIDDEN, 4 + n, 0), "team": 2, "obfuscatedPuuid": "", "obfuscatedSummonerId": 0} for n in range(1, 6)],
            "timer": {"adjustedTimeLeftInPhase": 12_000 if picking else 41_000, "internalNowInEpochMs": NOW - 70_000,
                      "isInfinite": False, "phase": phase, "totalTimeInPhase": 15_000 if picking else 60_000},
            "trades": [] if picking else [{"cellId": n - 1, "id": n, "state": "AVAILABLE"} for n in range(2, 6)]}


dump("champ-select-session.pick.json", champ_select("BAN_PICK", True))
dump("champ-select-session.json", champ_select("FINALIZATION", False))
dump("subset-champion-list.json", CARDS)
dump("champ-select-session.404.json", {"errorCode": "RPC_ERROR", "httpStatus": 404, "implementationDetails": {},
                                       "message": "No active delegate"})

# ---------------------------------------------------------------- 其他 LCU
dump("ready-check.json", {"declinerIds": [], "dodgeWarning": "None", "playerResponse": "None", "state": "InProgress",
                          "suppressUx": False, "timer": 2.0})
dump("current-summoner.json", {
    "accountId": ME["sid"], "displayName": "", "gameName": ME["name"], "internalName": "", "nameChangeFlag": False,
    "percentCompleteForNextLevel": 42, "privacy": "PUBLIC", "profileIconId": ME["icon"], "puuid": ME["puuid"],
    "rerollPoints": {"currentPoints": 0, "maxRolls": 0, "numberOfRolls": 0, "pointsCostToRoll": 0, "pointsToReroll": 0},
    "summonerId": ME["sid"], "summonerLevel": ME["lvl"], "tagLine": ME["tag"], "unnamed": False,
    "xpSinceLastLevel": 1344, "xpUntilNextLevel": 3200})
dump("entitlements-token.json", {"accessToken": "FAKE-ACCESS-TOKEN", "entitlements": [], "issuer": "https://example.invalid",
                                 "subject": ME["puuid"], "token": "FAKE-ENTITLEMENTS-TOKEN"})
dump("league-session-token.json", "FAKE-LEAGUE-SESSION-TOKEN")


def member(p, leader):
    return {"puuid": p["puuid"], "summonerId": p["sid"], "summonerIconId": p["icon"], "summonerName": "",
            "summonerInternalName": "", "summonerLevel": p["lvl"], "isLeader": leader, "isSpectator": False, "isBot": False,
            "ready": True, "teamId": 0, "firstPositionPreference": "", "secondPositionPreference": ""}


dump("lobby.json", {"partyId": "f057c0de-party", "partyType": "closed", "canStartActivity": True,
                    "members": [member(ME, True), member(PLAYERS[2], False)], "localMember": member(ME, True),
                    "invitations": [], "restrictions": [], "warnings": [],
                    "gameConfig": {"queueId": QUEUE, "gameMode": "KIWI", "mapId": 12, "isCustom": False, "maxLobbySize": 5,
                                   "maxTeamSize": 5, "allowablePremadeSizes": [1, 2, 3, 4, 5], "premadeSizeAllowed": True,
                                   "isLobbyFull": False, "pickType": ""}})


def item_set(uid, title, champs, maps, blocks, sortrank=0, **extra):
    return {"associatedChampions": champs, "associatedMaps": maps,
            "blocks": [{"hideIfSummonerSpell": "", "items": [{"count": c, "id": str(i)} for i, c in items],
                        "showIfSummonerSpell": "", "type": t} for t, items in blocks],
            "map": "any", "mode": "any", "preferredItemSlots": [], "sortrank": sortrank, "startedFrom": "blank",
            "title": title, "type": "custom", "uid": uid, **extra}


dump("item-sets.json", {"accountId": ME["sid"], "timestamp": NOW - DAY, "itemSets": [
    item_set("f057c0de-user-0001", "我自己的犽宿（不准動）", [157], [11], [("出門", [(1055, 1), (2003, 2)]), ("核心", [(6673, 1), (3031, 1)])],
             sortrank=3, futureUnknownField={"keep": "me"}),
    item_set("f057c0de-user-0002", "通用防裝", [], [], [("防禦", [(3143, 1), (3075, 1)])], sortrank=1),
    item_set("othertool-157-aram", "[別的工具] 犽宿", [157], [12], [("核心", [(6673, 1)])]),
    item_set("frostline-157-2400", "霜線｜犽宿（舊）", [157], [12], [("舊推薦", [(3006, 1), (6673, 1)])]),
]})

# ---------------------------------------------------------------- 局內 Live Client Data
SPELL = {"One": ("閃現", "SummonerFlash"), "Two": ("標記", "SummonerSnowball")}


def live_player(r):
    p, hid = r["p"], r["p"] is HIDDEN
    c = CH[r["champ"]]
    name, tag = (c["name"], "") if hid else (p["name"], p["tag"])
    full = f"{name}#{tag}" if tag else name
    items = [{"canUse": False, "consumable": False, "count": 1, "displayName": IT[str(i)]["name"], "itemID": i,
              "price": IT[str(i)]["priceTotal"], "rawDescription": f"GeneratedTip_Item_{i}_Description",
              "rawDisplayName": f"Item_{i}_Name", "slot": s} for s, i in enumerate(r["items"][:2]) if i]
    spells = {f"summonerSpell{k}": {"displayName": n, "rawDescription": f"GeneratedTip_SummonerSpell_{raw}_Description",
                                    "rawDisplayName": f"GeneratedTip_SummonerSpell_{raw}_DisplayName"}
              for k, (n, raw) in SPELL.items()}
    return {"championName": c["name"], "isBot": False, "isDead": p["n"] == 8, "items": items, "level": 9 + p["n"] % 3,
            "position": "", "rawChampionName": f"game_character_displayname_{c['riotId']}", "rawSkinName": "",
            "respawnTimer": 11.2 if p["n"] == 8 else 0.0, "riotId": full, "riotIdGameName": name, "riotIdTagLine": tag,
            "runes": {}, "scores": {"assists": 6 + p["n"] % 4, "creepScore": 10 + p["n"], "deaths": 3 + p["n"] % 3,
                                    "kills": 2 + p["n"] % 5, "wardScore": 0.0},
            "skinID": 0, "summonerName": full, "summonerSpells": spells, "team": "ORDER" if r["team"] == 100 else "CHAOS"}


def ability(slot, lv):
    return {"abilityLevel": lv, "displayName": f"技能 {slot}", "id": f"Yasuo{slot}", "rawDescription": "", "rawDisplayName": ""}


GAME_DATA = {"gameMode": "KIWI", "gameTime": 412.5, "mapName": "Map12", "mapNumber": 12, "mapTerrain": "Default"}
PL = [live_player(r) for r in LIVE["ps"]]
dump("liveclientdata.allgamedata.json", {
    "activePlayer": {"abilities": {"Passive": {k: v for k, v in ability("Passive", 0).items() if k != "abilityLevel"},
                                   **{s: ability(s, n) for s, n in (("Q", 5), ("W", 1), ("E", 3), ("R", 1))}},
                     "championStats": {"abilityHaste": 0.0, "abilityPower": 0.0, "armor": 62.0, "attackDamage": 148.0,
                                       "attackSpeed": 1.31, "critChance": 0.5, "currentHealth": 1210.0, "magicResist": 41.0,
                                       "maxHealth": 1690.0, "moveSpeed": 390.0, "resourceMax": 100.0, "resourceType": "SHIELD",
                                       "resourceValue": 40.0, "tenacity": 0.0},
                     "currentGold": 734.0, "fullRunes": {"generalRunes": [], "statRunes": []}, "level": PL[0]["level"],
                     "riotId": PL[0]["riotId"], "riotIdGameName": ME["name"], "riotIdTagLine": ME["tag"],
                     "summonerName": PL[0]["riotId"], "teamRelativeColors": True},
    "allPlayers": PL,
    "events": {"Events": [{"EventID": 0, "EventName": "GameStart", "EventTime": 0.02},
                          {"EventID": 1, "EventName": "MinionsSpawning", "EventTime": 65.0},
                          {"Acer": ME["name"], "AcingTeam": "ORDER", "EventID": 2, "EventName": "Ace", "EventTime": 301.4}]},
    "gameData": GAME_DATA})
dump("liveclientdata.gamestats.json", GAME_DATA)


# ---------------------------------------------------------------- 結算
def eog_stats(rows):
    def f(key):
        return sum(r[key] for r in rows)
    s = {"CHAMPIONS_KILLED": f("k"), "NUM_DEATHS": f("d"), "ASSISTS": f("a"), "GOLD_EARNED": f("gold"), "MINIONS_KILLED": f("cs"),
         "NEUTRAL_MINIONS_KILLED": 0, "TOTAL_DAMAGE_DEALT_TO_CHAMPIONS": f("dmg"),
         "PHYSICAL_DAMAGE_DEALT_TO_CHAMPIONS": f("phys"), "MAGIC_DAMAGE_DEALT_TO_CHAMPIONS": f("magic"),
         "TRUE_DAMAGE_DEALT_TO_CHAMPIONS": f("true"), "TOTAL_DAMAGE_DEALT": f("dmg") * 3, "TOTAL_DAMAGE_TAKEN": f("taken"),
         "TOTAL_DAMAGE_SELF_MITIGATED": f("mitig"), "TOTAL_HEAL": f("heal"), "TOTAL_HEAL_ON_TEAMMATES": f("allyheal"),
         "TOTAL_DAMAGE_SHIELDED_ON_TEAMMATES": f("shield"), "TIME_CCING_OTHERS": f("cc"),
         "TOTAL_TIME_CROWD_CONTROL_DEALT": f("cc") * 9, "TOTAL_DAMAGE_DEALT_TO_TURRETS": f("tower"),
         "TOTAL_DAMAGE_DEALT_TO_BUILDINGS": f("tower"), "TOTAL_TIME_SPENT_DEAD": f("dead"),
         "LARGEST_MULTI_KILL": max(r["multi"] for r in rows), "GAME_ENDED_IN_EARLY_SURRENDER": 0,
         ("WIN" if rows[0]["win"] else "LOSE"): 1}
    if len(rows) == 1:
        s["LEVEL"] = rows[0]["level"]
        s.update({f"PLAYER_AUGMENT_{i + 1}": a for i, a in enumerate(rows[0]["augs"])})
    return s


def eog_player(r):
    p, hid = r["p"], r["p"] is HIDDEN
    return {"botPlayer": False, "championId": r["champ"], "championName": CH[r["champ"]]["name"],
            "championSquarePortraitPath": f"/lol-game-data/assets/v1/champion-icons/{r['champ']}.png",
            "detectedTeamPosition": "", "gameId": LIVE_GID, "isLocalPlayer": p is ME, "items": r["items"], "leaver": False,
            "leaves": 0, "level": p["lvl"], "losses": 0, "profileIconId": p["icon"], "puuid": "" if hid else p["puuid"],
            "riotIdGameName": "" if hid else p["name"], "riotIdTagLine": "" if hid else p["tag"], "selectedPosition": "NONE",
            "severeTransgressor": False, "skinEmblemPaths": [], "skinSplashPath": "", "skinTilePath": "",
            "spell1Id": r["spells"][0], "spell2Id": r["spells"][1], "stats": eog_stats([r]),
            "summonerId": 0 if hid else p["sid"], "summonerName": "", "teamId": r["team"], "wasAfk": False, "wins": 0}


def eog_team(tid):
    rows = [r for r in LIVE["ps"] if r["team"] == tid]
    return {"fullId": "", "isBottomTeam": tid == 100, "isPlayerTeam": tid == 100, "isWinningTeam": rows[0]["win"],
            "memberStatusString": "", "name": "", "players": [eog_player(r) for r in rows], "stats": eog_stats(rows),
            "tag": "", "teamId": tid}


ZERO = ("basePoints battleBoostIpEarned boostIpEarned boostXpEarned firstWinBonus globalBoostXpEarned ipEarned ipTotal "
        "loyaltyBoostXpEarned missionsXpEarned rpEarned timeUntilNextFirstWinBonus xbgpBoostXpEarned").split()
dump("eog-stats-block.json", {
    **{k: 0 for k in ZERO}, "causedEarlySurrender": False, "currentLevel": ME["lvl"], "difficulty": "",
    "earlySurrenderAccomplice": False, "endOfGameTimestamp": LIVE["end"], "experienceEarned": 210, "experienceTotal": 1554,
    "gameEndedInEarlySurrender": False, "gameId": LIVE_GID, "gameLength": LIVE["dur"], "gameMode": "KIWI",
    "gameMutators": [BLOOM], "gameType": "MATCHED_GAME", "invalid": False, "leveledUp": False,
    "localPlayer": eog_player(LIVE["ps"][0]), "mucJwtDto": {"channelClaim": "", "domain": "", "jwt": "", "targetRegion": ""},
    "multiUserChatId": "", "multiUserChatPassword": "", "myTeamStatus": "", "newSpells": [], "nextLevelXp": 3200,
    "preLevelUpExperienceTotal": 0, "preLevelUpNextLevelXp": 0, "previousLevel": ME["lvl"], "previousXpTotal": 1344,
    "queueType": "KIWI", "ranked": False, "reportGameId": LIVE_GID,
    "rerollData": {"pointChangeFromChampionsOwned": 0, "pointChangeFromGameplay": 0, "pointsUntilNextReroll": 0,
                   "pointsUsed": 0, "previousPoints": 0, "rerollCount": 0, "totalPoints": 0},
    "teamEarlySurrendered": False, "teams": [eog_team(100), eog_team(200)]})

print("世界局數", len(WORLD), "｜本人局數", len(mine), "｜json 檔數", len(list(HERE.glob("*.json"))))
