# 模擬客戶端假資料

給開發和測試用，不用開遊戲也能跑完「選角 → 載入 → 對局中 → 結算」。

- 名字、識別碼、對局編號、數值**全部虛構**。識別碼一律 `f057c0de-` 開頭，對局編號一律 `99000…`，看到就知道是假的。
- 英雄、海克斯、裝備編號是真的公開靜態編號（取自同層 `../aramkit/res-*.json`，ARAMKit 16.24）。
- 重新產生：`python _generate.py`。亂數種子固定，重跑結果一字不差。
- 介面說明與每個欄位的可信程度，見 `docs/客戶端介面.md`。

## 檔案對照

| 檔案 | 模擬的請求 |
|---|---|
| `gameflow-phase.sequence.json` | 一場對局的階段順序，模擬客戶端照這個切換 |
| `gameflow-session.champselect.json` | `GET /lol-gameflow/v1/session`，選角中：兩隊名單是空的 |
| `gameflow-session.loading.json` | 同上，`GameStart`：**故意讓名單是空的**（最差情況） |
| `gameflow-session.inprogress.json` | 同上，`InProgress`：載入畫面與對局中共用，10 人到齊 |
| `gameflow-session.endofgame.json` | 同上，`EndOfGame` |
| `champ-select-session.pick.json` | `GET /lol-champ-select/v1/session`，選卡片中，`theirTeam` 是空陣列 |
| `champ-select-session.json` | 同上，倒數階段，有替補席，`theirTeam` 是 5 個空格 |
| `champ-select-session.404.json` | 同上，不在選角時的 404 內容 |
| `subset-champion-list.json` | `GET /lol-lobby-team-builder/champ-select/v1/subset-champion-list` |
| `ready-check.json` | `GET /lol-matchmaking/v1/ready-check` |
| `current-summoner.json` | `GET /lol-summoner/v1/current-summoner` |
| `lobby.json` | `GET /lol-lobby/v2/lobby`（本人＋1 位隊友） |
| `item-sets.json` | `GET /lol-item-sets/v1/item-sets/{summonerId}/sets` |
| `entitlements-token.json`、`league-session-token.json` | 兩種權杖端點。內容是假字串，**刻意不是 JWT**：解析不出到期時間也不能當掉 |
| `sgp-match-history.SUMMARY.full.json` | SGP `player/{puuid}/SUMMARY`：本人最近 3 局、每局 10 人、欄位完整、三張地圖各一 |
| `sgp-world.compact.json` | 121 局的精簡戰績，給「查每個人的戰績」用（見下） |
| `sgp-match-history.empty.json` | 查得到人但沒有戰績 |
| `sgp-game.TW2_9900000500.json` | SGP 單局 SUMMARY：本局打完的結果 |
| `lcu-match-history.list.json` | LCU 戰績清單：每局**只有本人 1 位** |
| `lcu-game.9900000500.json` | LCU 單局：10 人 |
| `liveclientdata.allgamedata.json`、`liveclientdata.gamestats.json` | `https://127.0.0.1:2999/liveclientdata/…` |
| `eog-stats-block.json` | `GET /lol-end-of-game/v1/eog-stats-block` |
| `players.json` | 虛構名冊與組隊答案。**不是任何真實端點**，只給測試對答案 |
| `_skeleton.json`、`_generate.py` | 產生器與欄位骨架，不是回應資料 |

## 模擬伺服器怎麼用 `sgp-world.compact.json`

`GET …/player/{puuid}/SUMMARY?startIndex=&count=&tag=` 收到後：

1. 留下 `metadata.participants` 含這個 puuid 的局。
2. 有 `tag` 就留下 `metadata.tags` 含它的局。
3. 檔案已經新到舊排好，直接取 `[startIndex, startIndex+count)`。
4. 沒有任何一局就回 `{"games":[]}`。

人物欄位是精簡版（41 個欄位＋6 個 `challenges`）。要測完整欄位的解析，用 `…SUMMARY.full.json`（153 個鍵，和真實樣本相同）。

## 故意埋的狀況

| 狀況 | 在哪裡 | 程式應該 |
|---|---|---|
| 隱藏的隊友 | 選角與對局的 5 號：`nameVisibilityType: "HIDDEN"`、`puuid` 空、只給 `obfuscatedPuuid` | 顯示「已隱藏」，不查、不用 `obfuscatedPuuid`、不拿別的資料回推 |
| 哨兵名字「不該出現的名字」 | 打完後的 SGP／LCU 單局裡 | 介面任何地方出現它就是隱私漏洞，可直接寫成測試 |
| 沒有戰績的新玩家 | 10 號「剛裝好遊戲」 | 顯示「資料不足」，不要給預設分數當真 |
| 重開局 | 世界裡 1 局，未滿 5 分鐘 | 不列入計算 |
| 經典風（queueId 2450） | 世界裡 1 局，`gameMode` 一樣是 `KIWI` | 用 queueId 濾掉，不能只看 `gameMode` |
| 碰巧同隊一次 | 1 號與 9 號 | 不能判成一起排 |
| 真的一起排 | 1＋2、3＋4、6＋7＋8，各同隊 12 次以上 | 要判得出來 |
| 對局編號超過 32 位元 | 所有 `gameId` | 用 64 位元整數 |
| 名字含空格、日文、16 字上限 | 3、7、8 號 | 介面不破版 |
| 使用者自己的出裝方案含未知欄位 | `item-sets.json` 第 1 筆的 `futureUnknownField` | 寫回時原封不動 |
| 別的工具寫的方案 | `item-sets.json` 第 3 筆 | 不能動 |

## 限制

- 這些是照文件與公開樣本的欄位做的，**沒有拿台服真實客戶端比對過**。
- `gameflow-session` 的 `queue.type`、`map.gameMutator`，`eog` 的 `PLAYER_AUGMENT_n`、`queueType`，隱藏玩家在各階段的實際樣子，都是推測值。
- 每人只有約 20 局，運氣成分大，不能拿來驗證隱藏分準不準。

欄位骨架整理自 [LeagueAkari](https://github.com/LeagueAkari/LeagueAkari)（MIT，© 2026 Hanxven）的測試快照，只取鍵名，不含任何玩家資料。
