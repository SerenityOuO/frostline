// 自己的戰績：最近每一場排在同一條線上，贏的在線上面、輸的在線下面，不知道輸贏的就停在線上。對局頁和戰績頁共用。
import { arrange, h, img } from '../core/dom.js'
import { api, res } from '../core/data.js'
import { hear } from '../core/host.js'
import { go, link } from '../core/router.js'
import { play, zoomed } from '../core/motion.js'
import { when } from '../core/format.js'
import { tooltip } from './tooltip.js'

const STEP = 40, MOST = 48   // 一場佔幾像素（和 games.css 的 .beat 一樣寬）、一次最多畫幾場
const SAID = { win: '贏', loss: '輸', remake: '重開' }
export const said = g => SAID[g.result] ?? ''
const onLine = games => games.filter(g => g.result !== 'remake')   // 重開的不算打過，不畫
export const myGames = () => api('games').then(d => d.games)

// ── 怎麼算。games 都是由新到舊；重開的、還不知道輸贏的都不算 ──
export const played = games => games.filter(g => g.result === 'win' || g.result === 'loss')
export const score = games => ({ won: games.filter(g => g.result === 'win').length, lost: games.filter(g => g.result === 'loss').length })
export const tell = ({ won, lost }) => `${won} 勝 ${lost} 敗`
/** 擊殺、陣亡、助攻，中間的斜線淡一點 */
export const slashed = s => [s.kills, h('i', null, '/'), s.deaths, h('i', null, '/'), s.assists]
/** 平均 KDA：擊殺加助攻全部加起來，除以陣亡全部加起來。還沒有數字的不算，都沒有是 null */
export function kda(games) {
  const all = games.map(g => g.score).filter(Boolean), sum = key => all.reduce((n, s) => n + s[key], 0)
  return all.length ? (sum('kills') + sum('assists')) / Math.max(1, sum('deaths')) : null
}
/** 最近這一串連贏或連輸幾場；一場都沒有是 null */
export function streak(games) {
  const all = played(games), end = all.findIndex(g => g.result !== all[0].result)
  return all.length ? { result: all[0].result, games: all.slice(0, end < 0 ? all.length : end) } : null
}
/** 自己的紀錄：是哪一場、多少。一樣高時留比較近的。五殺算總共幾次，連勝給最近那一串最長的 */
export function bests(games) {
  const all = played(games), told = all.filter(g => g.score)
  const top = key => told.reduce((best, g) => (g.score[key] > (best?.score[key] ?? 0) ? g : best), null)
  let run = 0, most = 0, last = null
  all.forEach((g, i) => {
    run = g.result === 'win' ? run + 1 : 0
    if (run > most) (most = run, last = all[i - run + 1])
  })
  return { damage: top('damage'), kills: top('kills'), pentas: { times: told.reduce((n, g) => n + g.score.pentas, 0), last: told.find(g => g.score.pentas) ?? null }, wins: { games: most, last } }
}
/** 每一種（英雄或海克斯）幾勝幾敗。of(一場) 給它算在哪幾種底下 */
export function tally(games, of) {
  const found = new Map()
  for (const g of played(games)) for (const key of new Set(of(g))) {
    const one = found.get(key) ?? { key, won: 0, lost: 0 }
    g.result === 'win' ? one.won++ : one.lost++
    found.set(key, one)
  }
  return [...found.values()]
}
/** 這一場特別的地方，重要的在前面。「最」都是和同場十個人比 */
export function marks({ score: s, result }) {
  if (!s || result === 'remake') return []
  const best = (key, text) => s.best.includes(key) && { key, text }
  return [s.pentas > 0 ? { key: 'multi', text: s.pentas > 1 ? `五殺 ${s.pentas} 次` : '五殺' } : s.quadras > 0 && { key: 'multi', text: '四殺' },
    best('damage', '傷害最高'), best('taken', '最能扛'), best('healed', '補血最多'), best('held', '控場最久'), best('towers', '拆塔最多'),
    s.deaths === 0 && { key: 'alive', text: '沒有陣亡' }].filter(Boolean)
}
/** 對戰紀錄要過一陣子才查得到，自己先離開的更久 */
export const settling = g => !g.score && Date.now() - g.at - (g.length ?? 0) * 1000 < 36e5
/** 這一場怎麼了，寫在每一列最前面 */
export const ending = g => ({ win: '勝利', loss: '失敗', remake: '重開' })[g.result] ?? (settling(g) ? '結算中' : '沒紀錄')

export const time = ms => new Date(ms).toLocaleTimeString('zh-TW', { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
export const face = (champions, id, size) => champions[id] ? img(champions[id].icon, size, champions[id].name) : h('span', { class: 'missing' })

/** 那條線。games 由新到舊；最新的在右邊，放不下的往左淡出去。open(一場)：按了頭像。
 *  few：只畫這麼多場，擠一點也要全部放得下。marked：標出正在連贏或連輸幾場 */
export function trail(champions, styles, open, few = 0, marked = false) {
  const el = h('div', { class: few ? 'trail few' : 'trail', style: few ? { '--few': few } : null }), nodes = new Map()
  const run = h('span', { class: 'beat-run', 'aria-hidden': 'true' })
  let shown = []
  const fit = () => el.classList.toggle('full', !few && shown.length * STEP > el.clientWidth)
  new ResizeObserver(fit).observe(el)

  const beat = g => {
    const name = champions[g.champion]?.name ?? '', about = [styles[g.style]?.name, `${when(g.at)} ${time(g.at)}`].filter(Boolean)
    return tooltip(h('button', { class: 'beat', type: 'button', data: { result: g.result ?? '' }, 'aria-label': [name, said(g), ...about].filter(Boolean).join('，'), onClick: () => open(g) },
      h('i'), h('span', { class: 'beat-face' }, face(champions, g.champion, 34))), () => [h('strong', null, name), h('p', { class: 'num' }, about.join('　')), g.score ? h('p', { class: 'num' }, [g.score.kills, g.score.deaths, g.score.assists].join(' / ')) : null].filter(Boolean))
  }
  el.update = games => {
    const next = onLine(games).slice(0, few || MOST), first = !nodes.size
    const from = new Map(shown.map(g => [g.id, nodes.get(g.id).getBoundingClientRect().left]))
    shown = next
    for (const g of next) {
      const drawn = JSON.stringify([g.result, g.style, !!g.score])   // 輸贏和流派可能晚一點才知道
      if (nodes.get(g.id)?.drawn !== drawn) nodes.set(g.id, Object.assign(beat(g), { drawn }))
    }
    arrange(el, next.map(g => nodes.get(g.id)))
    fit()
    if (marked) mark(games, next)
    if (first) play(el, [{ clipPath: 'inset(0 100% 0 0)' }, { clipPath: 'inset(0)' }], 700)
    for (const [i, g] of next.entries()) {
      const node = nodes.get(g.id), was = from.get(g.id), left = node.getBoundingClientRect().left
      if (was != null) { if (Math.abs(was - left) > .5) play(node, [{ transform: `translateX(${(was - left) / zoomed(node)}px)` }, { transform: 'none' }], 420) }
      else play(node.querySelector('.beat-face'), [{ opacity: 0, transform: 'scale(.5)' }, { transform: 'scale(.8)', offset: .3 }, {}], 560, first ? Math.max(0, left - el.getBoundingClientRect().left) * .45 : i * 20)   // 從線上走到自己的位置
    }
  }
  // 連贏寫在線的上面，連輸寫在下面，剛好橫跨那幾場。放在最新的那一場裡面，寬度用幾場來算，視窗怎麼變都對得齊
  function mark(games, next) {
    const now = streak(games), was = run.textContent
    run.remove()
    if (!now || now.games.length < 2) return
    const at = next.findIndex(g => g.id === now.games[0].id), last = next.findLastIndex(g => now.games.includes(g))
    run.dataset.result = now.result
    run.style.setProperty('--n', last - at + 1)
    run.textContent = `${now.games.length} 連${now.result === 'win' ? '勝' : '敗'}`
    nodes.get(now.games[0].id).append(run)
    if (run.textContent !== was) play(run, [{ opacity: 0, clipPath: 'inset(0 0 0 100%)' }, { opacity: 1, clipPath: 'inset(0)' }], 560, was ? 200 : 700)
  }
  return el
}

/** 對局頁沒在打的時候：最近幾場。按標題看全部，按頭像直接到那一場。over(贏還是輸)：結算畫面上的這一場，不知道是 null */
export function recent(champions, over) {
  const line = trail(champions, {}, g => go('/games', { focus: String(g.id) }))
  const el = h('section', { class: 'recent', id: 'recent', hidden: true }, h('header', null, h('h2', null, link(h('a', null, '最近'), '/games'))), line)
  let some = false, wanted = false
  const show = () => { el.hidden = !(some && wanted) }
  const load = () => api('games').then(({ games, ended }) => {
    some = onLine(games).length > 0; show(); if (some) line.update(games)
    const result = games.find(g => g.id === ended)?.result
    over(result === 'win' || result === 'loss' ? { win: result === 'win' } : null)
  }, () => {})
  el.update = resting => { wanted = resting; show() }
  el.dispose = hear('games', load)
  load()
  return el
}
