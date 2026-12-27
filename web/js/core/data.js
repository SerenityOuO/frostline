// 資料入口。只負責拿資料與記住目前的版本、分段；畫面怎麼算、怎麼畫由各頁決定。
import { hear } from './host.js'
import { h, $ } from './dom.js'
import { fixRoles } from './roles.js'

const cache = new Map()
const listeners = new Set()

export const state = { bracket: 'all', version: 'latest', theme: 'system', font: 'sans', zoom: 100, info: null }
export const ZOOMS = [90, 100, 110, 125, 150]   // 介面可以放大幾 %，主程式也只認這幾個
export const onChange = fn => { listeners.add(fn); return () => listeners.delete(fn) }

export async function api(path, options) {
  const res = await fetch(`/api/${path}`, options)
  if (!res.ok) {
    let message = `讀取失敗（${res.status}）`
    try { message = (await res.json()).error || message } catch { /* 不是 JSON 就用預設訊息 */ }
    throw Object.assign(new Error(message), { status: res.status })
  }
  return res.json()
}
function once(key, load) {
  if (!cache.has(key)) cache.set(key, load().catch(e => { cache.delete(key); throw e }))
  return cache.get(key)
}

const versionList = async () => { state.versions = (await api('ak/data/versions.json')).versions }
// 第一次打開又拿不到：連有哪些版本都不知道，什麼都畫不出來。講清楚原因，過一下自己再試，不用等人來按。
// 對局中主程式不連網，那時不是網路的問題，按了也沒用，所以不放按鈕，打完就會載入
async function firstVersions() {
  for (;;) {
    try { return await versionList() } catch {
      const { phase } = await api('live').catch(() => ({})), playing = phase === 'game' || phase === 'loading'
      await new Promise(again => {
        const timer = setTimeout(again, playing ? 3000 : 15000)
        $('#outlet').replaceChildren(h('section', { class: 'page empty' }, ...(playing
          ? [h('h1', null, '打完就會載入'), h('p', null, '第一次打開要先下載統計資料。霜線在對局中不連網，等這場打完會自己載入。')]
          : [h('h1', null, '資料沒有載入'), h('p', null, '這台電腦還沒有統計資料，現在又連不上資料網站。請確認網路連線，連上後會自己載入。'),
              h('button', { class: 'btn', type: 'button', onClick: e => { e.target.disabled = true; clearTimeout(timer); again() } }, '再試一次')])))
      })
    }
  }
}

export async function boot() {
  const [, saved] = await Promise.all([firstVersions(), api('settings').catch(() => ({}))])
  Object.assign(state, saved)
  pickVersion()
  // 別處改了設定（例如系統匣），主程式會送來整份；只把真的變了的通知出去，免得整頁重畫
  hear('settings', next => {
    const changed = Object.entries(next).filter(([k, v]) => JSON.stringify(v) !== JSON.stringify(state[k]))
    if (changed.length) apply(Object.fromEntries(changed))
  })
}
function pickVersion() {
  const latest = state.versions.find(v => v.version === state.version) || state.versions[0]
  state.info = latest
}
function apply(patch) {
  Object.assign(state, patch)
  if ('version' in patch || 'bracket' in patch) stale()
  pickVersion()
  for (const fn of listeners) fn(patch)
}
// 遊戲和資料差一版時要講清楚。自己挑舊版本來看的不用提醒
export function lag(game) {
  if (!game || state.version !== 'latest') return ''
  const data = state.info.version, [a, b] = [game, data].map(v => v.split('.').map(Number)), ahead = a[0] - b[0] || a[1] - b[1]
  return ahead > 0 ? `遊戲已經是 ${game} 版，資料還是 ${data} 版` : ahead < 0 ? `資料已經是 ${data} 版，遊戲還是 ${game} 版` : ''
}
let saving = Promise.resolve()
export function set(patch) {
  saving = saving.then(() => api('settings', { method: 'PUT', body: JSON.stringify(patch) })).catch(() => {})   // 連著改兩次時，後改的要後存
  apply(patch)
}

// 要數電腦上開著哪些程式的，一次約 0.1 秒：上次的先拿去畫，新的到了再換上。later 是新的那一份，本來就是新的就沒有
const lately = new Map()
export async function recall(path) {
  const fresh = api(path).then(got => { lately.set(path, got); return got })
  fresh.catch(() => {})
  if (!lately.has(path)) return { now: await fresh.catch(() => null), later: null }
  return { now: lately.get(path), later: fresh }
}
/** 滑鼠移到按鈕上就先問，按下去時已經有了 */
export const warm = (...paths) => { for (const path of paths) recall(path) }

/** 剛改的設定存好了，再問才會是新的 */
export const settled = () => saving

export const stats = file => {
  const p = `ak/${state.info.dataPath}/stats/${state.bracket}/${file}.json`
  return once(p, () => api(p))
}
// 只有 ARAMKit 有的東西（選取率、藍紅方、出裝）。拿不到是 null，平均照樣能看
export const extra = file => stats(file).catch(() => null)
// 幾個網站的平均，主程式照存下來的分段與版本算好；剛改完設定要等它存好再問。
// 主程式每次都要重讀三站的檔案，慢的時候要 0.3 秒，換頁不能等它：問過的先用上次的，背後再問一次給下次用。
// 資料真的換了，whenNewer 和下面都會走 apply，那時全部丟掉重問。sources 是這份用哪幾站的哪一份算的
const averages = new Map()
let turn = 0   // 丟掉過幾次；丟掉之前問的，回來時已經是舊的
/** 知道資料換了：下次重新問，不先拿舊的 */
export const stale = () => { averages.clear(); turn++ }
export async function avg(file) {
  await saving
  const fresh = ask(file)
  if (!averages.has(file)) return fresh
  fresh.catch(() => {})
  return averages.get(file)
}
async function ask(file) {
  const mine = turn, got = await api(`avg/${file}`)
  if (mine === turn) averages.set(file, got)
  const kit = got.sources?.[0], { version, dataDate } = state.info
  // ARAMKit 換了新的一份：手上的版本清單也要跟著換，不然選取率、出裝會是上一份的
  if (kit?.version && (kit.version !== version || (kit.date && kit.date !== dataDate))) {
    await versionList().catch(() => {})
    pickVersion()
    if (state.info.version !== version || state.info.dataDate !== dataDate) apply({ version: state.version })
  }
  return got
}
// 頁面（el）開著時資料換了，就整頁換一次新的；還有一站沒抓完時問得勤一點。
// 使用者已經在這頁點過或打過字就不動它，免得挑好的條件不見，下次打開再換
export function whenNewer(el, ...used) {
  const had = used.map(u => JSON.stringify(u.sources)), touches = ['pointerdown', 'keydown']
  let timer = 0
  const stop = () => { clearTimeout(timer); timer = null; for (const t of touches) removeEventListener(t, stop, true) }
  const look = async () => {
    const now = el.isConnected ? await api('sources').catch(() => null) : null
    if (!el.isConnected) stop()
    if (timer === null) return
    if (now && had.some(one => one !== JSON.stringify(now.sources))) { stop(); apply({ version: state.version }) }
    else timer = setTimeout(look, now?.updating ? 5e3 : 3e5)
  }
  for (const t of touches) addEventListener(t, stop, true)
  timer = setTimeout(look, 5e3)
}
export const res = file => {
  const p = `ak/${state.info.resourcePath}/zh-TW/resources/${file}.json`
  return once(p, () => file === 'champions' ? api(p).then(fixRoles) : api(p))
}
