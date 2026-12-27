// 影片頁共用的部分：拿資料、連殺的叫法、星號、圖示。
import { h, img } from '../core/dom.js'
import { api, res } from '../core/data.js'
import { play, SPRING } from '../core/motion.js'
import { when } from '../core/format.js'
import { go } from '../core/router.js'

/** 剪好的影片（新的在前面）、現在的問題、用遊戲裡的英文代號查英雄，和這支影片是戰績裡的哪一場 */
export async function load() {
  const [data, champions, { games }] = await Promise.all([api('clips'), res('champions').catch(() => ({})), api('games').catch(() => ({ games: [] }))])
  const heroes = new Map(Object.entries(champions).map(([id, c]) => [c.riotId?.toLowerCase(), { ...c, id: Number(id) }]))
  const hero = alias => heroes.get(alias?.toLowerCase())
  // 影片記的是第一殺的時間，落在哪一場裡面就是那一場。開打時間有的是配好那一刻，會早一兩分鐘
  const gameOf = clip => {
    const id = hero(clip.champion)?.id, at = Date.parse(clip.at)
    return id && games.find(g => g.champion === id && at >= g.at - 6e4 && at <= g.at + (g.length ?? 3600) * 1000 + 3e5)
  }
  return { ...data, hero, gameOf }
}
export const post = (what, body) => api(`clips/${what}`, { method: 'POST', body: JSON.stringify(body) })
// 縮短之後檔名沒變、內容變了，所以網址要帶版本
export const file = (clip, what) => `/api/clips/${encodeURIComponent(clip.id)}/${what}?v=${clip.version}`
export const pathOf = clip => `/videos/${encodeURIComponent(clip.id)}`

/** 清單上的樣子：一天一天，每天一場一場，一場裡最精彩的在最前面。[[哪一天, [[哪一場, 那一場的影片]…]]…] */
const grand = c => c.streak >= 2 ? c.streak : c.peak == null ? c.streak : 1.5
const best = (a, b) => grand(b) - grand(a) || a.at.localeCompare(b.at)
export const byDay = clips => [...Map.groupBy(clips, c => when(Date.parse(c.at)))].map(([day, list]) => [day, [...Map.groupBy(list, c => c.match || c.id)].map(([match, some]) => [match, some.sort(best)])])
/** 照清單上的順序排成一排，播放頁左右換影片用 */
export const inRow = clips => byDay(clips).flatMap(([, games]) => games.flatMap(([, some]) => some))

/** 按了英雄就到戰績的那一場。合輯、戰績裡沒有的（刪掉了、別的帳號打的）就只是名字 */
export function toGame(clip, data, attrs, ...inside) {
  const game = data.gameOf(clip)
  return game ? h('button', { ...attrs, class: `${attrs.class ?? ''} to-game`.trim(), type: 'button', title: '看這場戰績', onClick: () => go('/games', { focus: String(game.id) }) }, inside) : null
}

/** 這支的頭像：一場的是那個英雄，合輯是裡面前四個 */
export const face = (clip, data, size) => clip.parts?.length
  ? h('span', { class: 'faces', style: { '--size': `${size}px` } }, clip.parts.slice(0, 4).map(p => data.hero(p)).map(hero => hero ? img(hero.icon, size >> 1) : h('i')))
  : data.hero(clip.champion) && img(data.hero(clip.champion).icon, size)

// 正在接的那一支：挑了哪些、怎麼接、放哪首歌。去別頁、關掉視窗、下次再打開都還在
export const draft = () => JSON.parse(localStorage.getItem('mix') ?? '{"clips":[]}')
export const keep = mix => localStorage.setItem('mix', JSON.stringify(mix))

// 連殺和評級用同一組金屬色：越難的越亮
export const METAL = { 2: 'C', 3: 'B', 4: 'A', 5: 'S' }
const metalOf = clip => METAL[Math.min(clip.streak, 5)] ?? (clip.peak == null ? 'D' : 'B')   // 沒有連殺、但一瞬間打掉對面一大截血的，和三殺同一種顏色
export const streak = clip => h('b', { class: `streak t${metalOf(clip)}` }, clip.label)
/** 時間軸上要標的：每一個擊殺，和一瞬間打掉很多血的那一刻 */
export const marksOf = clip => clip.peak == null ? clip.kills : [...clip.kills, { at: clip.peak, burst: true }].sort((a, b) => a.at - b.at)

const svg = d => {
  const [s, p] = ['svg', 'path'].map(t => document.createElementNS('http://www.w3.org/2000/svg', t))
  s.setAttribute('viewBox', '0 0 24 24'); s.setAttribute('aria-hidden', 'true')
  p.setAttribute('d', d); s.append(p)
  return s
}
// 三角形切成左右兩塊，點的順序和兩條直線一樣，才能直接從一個變成另一個
const PLAY = 'M8 5.2L13.6 8.7L13.6 15.3L8 18.8zM13.5 8.6L19 12L19 12L13.5 15.4z', PAUSE = 'M7.5 5L10.7 5L10.7 19L7.5 19zM13.3 5L16.5 5L16.5 19L13.3 19z'
export const morphTo = (picture, playing) => picture.firstChild.setAttribute('d', playing ? PAUSE : PLAY)
const SPEAKER = 'M4 9.5v5h3.5L12 19V5L7.5 9.5z'
export const icon = {
  star: () => svg('M12 3.2l2.7 5.6 6.1.8-4.5 4.2 1.1 6.1L12 17l-5.4 2.9 1.1-6.1L3.2 9.6l6.1-.8z'),
  join: () => svg('M5 7l7 5-7 5zM19 7l-7 5 7 5z'),
  cross: () => svg('M7 7l10 10M17 7L7 17'),
  bolt: () => svg('M13 3L5.5 13.4h5.3L10 21l8.5-11.2h-5.8z'),
  plus: () => svg('M12 5v14M5 12h14'),
  out: () => svg('M9 6h9v9M18 6L7 17'),
  play: () => svg(PLAY),
  full: () => svg('M4 9V4h5M15 4h5v5M20 15v5h-5M9 20H4v-5'),
  loud: () => svg(SPEAKER + 'M15.5 9a4 4 0 0 1 0 6M18.2 6.4a8 8 0 0 1 0 11.2'),
  mute: () => svg(SPEAKER + 'M16 9.7l4.6 4.6M20.6 9.7L16 14.3'),
}

/** 收藏的不會被自動刪掉。沒有存成就變回來 */
export function starButton(clip) {
  const b = h('button', { class: 'star', type: 'button', 'aria-label': '收藏', 'aria-pressed': String(clip.star), title: '收藏的不會被自動刪掉' }, icon.star())
  const show = on => { clip.star = on; b.setAttribute('aria-pressed', String(on)) }
  b.addEventListener('click', () => {
    const on = !clip.star
    show(on)
    play(b.firstChild, [{ scale: on ? .4 : .8 }, { scale: 1 }], on ? 760 : 420, 0, SPRING)
    if (on) play(b, [{ opacity: .9, scale: .35 }, { opacity: 0, scale: 1.5 }], 620, 60, undefined, '::after')
    post('star', { name: clip.id, on }).catch(() => show(!on))
  })
  return b
}

// 格子裡正在播的、在播放頁拖過來的那支直接交給下一頁，不用重新打開，畫面不會斷。從播放頁回來時，也知道要縮回哪一格
// more：在播放頁左右換的時候，接著看直式還是橫式、是不是全螢幕、從哪一邊來的
let lent = null, seen = null, doomed = null
export const lend = (id, film, more) => { lent = { id, film, ...more } }
export function borrow(id) { const it = lent?.id === id ? lent : null; lent = null; seen = id; return it }
export function returning() { const id = seen; seen = null; return id }
// 影片頁和「接成一支」之間，挑的那幾張一路飛過去：離開的那頁說有哪些、各在哪裡，到的那頁取一樣的名字，瀏覽器就會接起來
let flock = []
const dub = (el, i) => {
  Object.assign(el.style, { viewTransitionName: `pick-${i}`, viewTransitionClass: 'pick' })
  setTimeout(() => Object.assign(el.style, { viewTransitionName: '', viewTransitionClass: '' }), 1500)
}
const near = r => r.width && r.bottom > 0 && r.top < innerHeight
export const fly = pairs => { flock = pairs.map(([id, el], i) => { if (i < 8 && el && near(el.getBoundingClientRect())) dub(el, i); return id }) }
export function flying() { const ids = flock; flock = []; return ids }
export const alight = (ids, find) => ids.slice(0, 8).forEach((id, i) => { const el = find(id); if (el) dub(el, i) })
// 在播放頁按了刪除：先回清單，縮回那一格之後才由清單刪，跟勾起來刪走同一條路
export const doom = id => { doomed = id }
export function condemned() { const id = doomed; doomed = null; return id }
