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
/** 幾勝幾敗。重開的、不知道輸贏的都不算 */
export const score = games => ({ won: games.filter(g => g.result === 'win').length, lost: games.filter(g => g.result === 'loss').length })
export const tell = ({ won, lost }) => `${won} 勝 ${lost} 敗`
export const time = ms => new Date(ms).toLocaleTimeString('zh-TW', { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
export const face = (champions, id, size) => champions[id] ? img(champions[id].icon, size, champions[id].name) : h('span', { class: 'missing' })

/** 那條線。games 由新到舊；最新的在右邊，放不下的往左淡出去。open(一場)：按了頭像 */
export function trail(champions, styles, open) {
  const el = h('div', { class: 'trail' }), nodes = new Map()
  let shown = []
  const fit = () => el.classList.toggle('full', shown.length * STEP > el.clientWidth)
  new ResizeObserver(fit).observe(el)

  const beat = g => {
    const name = champions[g.champion]?.name ?? '', about = [styles[g.style]?.name, `${when(g.at)} ${time(g.at)}`].filter(Boolean)
    return tooltip(h('button', { class: 'beat', type: 'button', data: { result: g.result ?? '' }, 'aria-label': [name, said(g), ...about].filter(Boolean).join('，'), onClick: () => open(g) },
      h('i'), h('span', { class: 'beat-face' }, face(champions, g.champion, 34))), () => [h('strong', null, name), h('p', { class: 'num' }, about.join('　'))])
  }
  el.update = games => {
    const next = onLine(games).slice(0, MOST), first = !nodes.size
    const from = new Map(shown.map(g => [g.id, nodes.get(g.id).getBoundingClientRect().left]))
    shown = next
    for (const g of next) {
      const drawn = JSON.stringify([g.result, g.style])   // 輸贏和流派可能晚一點才知道
      if (nodes.get(g.id)?.drawn !== drawn) nodes.set(g.id, Object.assign(beat(g), { drawn }))
    }
    arrange(el, next.map(g => nodes.get(g.id)))
    fit()
    if (first) play(el, [{ clipPath: 'inset(0 100% 0 0)' }, { clipPath: 'inset(0)' }], 700)
    for (const [i, g] of next.entries()) {
      const node = nodes.get(g.id), was = from.get(g.id), left = node.getBoundingClientRect().left
      if (was != null) { if (Math.abs(was - left) > .5) play(node, [{ transform: `translateX(${(was - left) / zoomed(node)}px)` }, { transform: 'none' }], 420) }
      else play(node.lastChild, [{ opacity: 0, transform: 'scale(.5)' }, { transform: 'scale(.8)', offset: .3 }, {}], 560, first ? Math.max(0, left - el.getBoundingClientRect().left) * .45 : i * 20)   // 從線上走到自己的位置
    }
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
