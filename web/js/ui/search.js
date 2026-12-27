import { h, img, sign, $ } from '../core/dom.js'
import { RATINGS, small } from '../core/features.js'
import { res } from '../core/data.js'
import { go } from '../core/router.js'
import { play } from '../core/motion.js'
import { RARITY } from './controls.js'
import { NICKNAMES } from './nicknames.js'

// 功能類結果：直接跳到那個功能，返回時回到它平常的上一層。最後一格是設定頁裡的哪一個開關
const FEATURES = [
  ['總覽', '/', '首頁 分布'], ['英雄排行', '/champions', '勝率 梯隊'], ['海克斯排行', '/augments', '強化符文 增幅'], ['裝備排行', '/items', '出裝'],
  ['海克斯機率', '/odds', '稀有度 白銀 黃金 稜彩 預測'], ['地圖與紅藍方', '/maps', '咆嘯深淵 高辛渡口 屠戮大橋'], ['趣味榜單', '/oddities', '冷門 克制 組合'],
  ['對局', '/live', '選角 即時 小視窗'], ['影片', '/videos', '剪片 精彩 片段 擊殺 錄影 回放 多殺 五殺 接成一支 合輯 合在一起 轉場 配樂 音樂'], ...(RATINGS ? [['隱藏分', '/rating', 'mmr 台服 查詢']] : []), ['設定', '/settings', '選項'],
  ['戰績', '/games', '紀錄 輸贏 勝敗 常玩 流派 小本子 近 20 場 全部場次'], ['生涯', '/career', '數據 分析 英雄分析 職業 類型 鬥士 法師 射手 刺客 輔助 坦克 kda 百分比 評級 比較'], ['成就', '/feats', '最高傷害 最多擊殺 五殺 四殺 連勝 個人紀錄 獎盃 徽章'], ['清除戰績', '/settings', '刪除 全部清除 清掉 紀錄', 'games'],
  ['自動接受對戰', '/settings', '自動接收 接受 準備 對局', 'autoAccept'], ['選角顯示英雄評級和最配隊友', '/settings', 't0 t1 選角 浮窗 候補 標出最配隊友的英雄 陣容 推薦 隊友換誰比較好 該換誰', 'overlaySelect'], ['把出裝放進商店', '/settings', '出裝 配裝', 'writeBuilds'],
  ['選海克斯時顯示評價', '/settings', '浮窗 推薦', 'overlayAugments'], ['跟著對面換防禦裝', '/settings', '物理 魔法 傷害 防禦 出裝', 'foeDamage'], ['評價怎麼顯示', '/settings', '等級 數字', 'augmentStyle'], ['評級叫法', '/settings', '夯 拉完了 s 級', 'tierNames'],
  ...(RATINGS ? [['開局顯示每個人的隱藏分', '/settings', '浮窗 mmr', 'overlayRatings'], ['閒時補資料', '/settings', '補戰績', 'idleFill'], ['清掉存下來的對戰紀錄', '/settings', '刪除 重來', 'wipe']] : []),
  ['自動轉換 ID', '/settings', '複製 剪貼簿 名稱', 'convertId'], ['名稱和 # 分成兩行', '/settings', '複製 換行', 'idTwoLines'],
  ['直播模式', '/settings', 'dc discord 720p 分享畫面', 'live'], ['直播帶哪些聲音', '/settings', 'dc discord 音效', 'sounds'],
  ['打完自動剪出精彩片段', '/settings', '自動剪片 影片 錄影 擊殺 highlight ffmpeg', 'clips'], ['幾連殺以上才剪', '/settings', '剪片 影片 雙殺 三殺 四殺 五殺 門檻 爆發', 'clipStreak'], ['影片存在哪裡', '/settings', '剪片 資料夾 位置 硬碟', 'clipFolder'], ['影片錄誰的聲音', '/settings', '剪片 麥克風 discord dc 音效', 'clipSounds'], ['影片解析度', '/settings', '剪片 畫質 1080p 2k 4k 橫式', 'clipHeight'], ['影片最多留多少', '/settings', '剪片 空間 容量 gb 刪除 舊的', 'clipLimit'],
  ['顏色', '/settings', '主題 深色 淺色', 'theme'], ['字體', '/settings', '字型 黑體 圓體 俐落 剛硬 圓潤 新細明體', 'font'], ['大小', '/settings', '放大 縮小 字太小 縮放 ctrl', 'zoom'], ['動畫', '/settings', '動態', 'motion'], ['開機自動啟動', '/settings', '開機時啟動', 'startWithWindows'],
  ['遊戲時收起視窗', '/settings', '記憶體 省 主視窗 休息', 'sleepInGame'], ['回報問題', '/settings', '紀錄檔 log bug 壞掉 故障 看不到 不能用 沒反應 聯絡 客服', 'report'], ['自動更新', '/settings', '新版 升級 下載', 'updates'], ['檢查更新', '/settings', '新版 版本 升級', 'version-now'], ['看哪個版本的統計', '/settings', '版本', 'version'], ['看哪些分段的統計', '/settings', '高分段 全分段', 'bracket'], ['更新數據', '/settings', '最新 太舊 重新整理 刷新 勝率 統計 資料', 'renew'], ['資料來源', '/settings', 'aramkit aramhex arammeta', 'sources'],
]
let index
const norm = s => String(s ?? '').toLowerCase().replace(/[\s·．.:：'’\-]/g, '')
async function build() {
  if (index) return index
  const [champions, augments, items] = await Promise.all([res('champions'), res('augments'), res('items')])
  const entry = (kind, path, id, o, sub, extra = '') => ({ kind, path: `${path}/${id}`, icon: o.icon, name: o.name, sub, keys: [o.name, o.title, o.slug, o.riotId, ...extra.split(' ')].map(norm).filter(Boolean) })
  index = [
    ...Object.entries(champions).map(([id, o]) => entry('英雄', '/champions', id, o, o.title, NICKNAMES[id])),
    ...Object.entries(augments).map(([id, o]) => entry('海克斯', '/augments', id, o, RARITY[o.rarity] ? `${RARITY[o.rarity]}海克斯` : '海克斯')),
    ...Object.entries(items).map(([id, o]) => entry('裝備', '/items', id, o, '裝備')),
    ...FEATURES.map(([name, path, words, focus]) => ({ kind: '功能', path, name, focus, sub: focus ? '設定' : '功能', keys: [name, ...words.split(' ')].map(norm) })),
  ]
  return index
}
const ROOMY = ['/career', '/feats']   // 小視窗沒有的
function find(q) {
  const k = norm(q), here = small() ? index.filter(e => !ROOMY.includes(e.path)) : index
  if (!k) return here.filter(e => e.kind === '功能' && !e.focus)
  const hits = []
  for (const e of here) {
    let best = 0
    for (const w of e.keys) best = Math.max(best, w === k ? 4 : w.startsWith(k) ? 3 : w.includes(k) ? 2 : 0)
    if (best) hits.push([best, e])
  }
  return hits.sort((a, b) => b[0] - a[0]).slice(0, 12).map(x => x[1])
}

/** 放大鏡：標題列上的和面板裡的是同一個 */
export const glass = () => sign('M11.6 7a4.6 4.6 0 1 1-9.2 0a4.6 4.6 0 0 1 9.2 0', 'M10.5 10.5l3.4 3.4')

let dialog, body, lens, input, list, active = 0, results = []
function create() {
  input = h('input', { type: 'text', id: 'q', autocomplete: 'off', spellcheck: 'false', 'aria-label': '搜尋', role: 'combobox', 'aria-expanded': 'true', 'aria-controls': 'q-list' })
  list = h('div', { class: 'find-list', id: 'q-list', role: 'listbox' })
  body = h('div', { class: 'find-body' }, input, list)
  dialog = h('dialog', { class: 'finder', 'aria-label': '搜尋' }, body, lens = glass())
  dialog.addEventListener('click', e => { if (e.target === dialog) dialog.close() })
  input.addEventListener('input', draw)
  input.addEventListener('keydown', e => {
    const step = { ArrowDown: 1, ArrowUp: -1 }[e.key]
    if (step) { e.preventDefault(); active = (active + step + results.length) % results.length; mark() }
    else if (e.key === 'Enter' && !e.isComposing && results[active]) { e.preventDefault(); open(results[active]) }
  })
  document.body.append(dialog)
}
function mark() {
  [...list.children].forEach((n, i) => { n.setAttribute('aria-selected', i === active); if (i === active) n.scrollIntoView({ block: 'nearest' }) })
}
function draw() {
  results = find(input.value)
  active = 0
  list.replaceChildren(...results.map((e, i) => h('button', { type: 'button', role: 'option', class: 'find-row', onClick: () => open(e), onPointermove: () => { if (active !== i) { active = i; mark() } } },
    e.icon ? img(e.icon, 32) : h('i', { class: 'find-line' }), h('span', null, e.name), h('small', null, e.sub))))
  if (!results.length) list.append(h('p', { class: 'note' }, `找不到「${input.value}」。可以試試俗稱或英文名。`))
  mark()
}
function open(e) {
  const q = input.value
  dialog.style.transition = 'none'   // 接著就換頁，面板直接收掉，不要跟換頁的動畫疊在一起
  dialog.close()
  $('#outlet').focus({ preventScroll: true }) // 不然焦點會回到搜尋鈕，換頁後還留著外框
  go(e.path, e.kind === '功能' ? { focus: e.focus } : { from: { kind: 'search', q } })
}
export async function openSearch(q = '') {
  if (!dialog) create()
  await build()
  if (dialog.open) return
  input.value = q
  draw()
  dialog.style.transition = ''
  dialog.showModal()
  input.select()
  unfold()
}
// 標題列的放大鏡飛進輸入框，面板從它那裡長出來，結果一列一列浮上來
function unfold() {
  const from = $('.titlebar .find .sign')?.getBoundingClientRect(), box = body.getBoundingClientRect(), to = lens.getBoundingClientRect()
  if (!from?.width) return
  body.style.transformOrigin = `${from.left + from.width / 2 - box.left}px ${from.top + from.height / 2 - box.top}px`
  play(body, [{ opacity: 0, transform: 'scale(.92)' }, { opacity: 1, transform: 'none' }], 380)
  // 左右和上下分開走，快慢不一樣，飛的路線就是一道弧
  play(lens, [{ translate: `${from.left - to.left}px 0` }, { translate: '0 0' }], 520)
  play(lens, [{ transform: `translateY(${from.top - to.top}px) scale(${from.width / to.width})` }, { transform: 'none' }], 520, 0, 'cubic-bezier(.45, 0, .15, 1)')
  ;[...list.children].slice(0, 9).forEach((row, i) => play(row, [{ opacity: 0, transform: 'translateY(10px)' }, { opacity: 1, transform: 'none' }], 360, 110 + i * 26))
}
export function bindSearch() {
  addEventListener('keydown', e => {
    if ((e.ctrlKey && e.key.toLowerCase() === 'k') || (e.key === '/' && !/INPUT|TEXTAREA/.test(document.activeElement?.tagName))) { e.preventDefault(); openSearch() }
  })
}
