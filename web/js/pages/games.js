// 戰績：自己打過的每一場。上面是同一條線，中間是哪位英雄、哪一派贏得多，下面一場一列。
// 按一位英雄或一派，整頁就只看那些場次；再按一次放開。
import { arrange, h } from '../core/dom.js'
import { res } from '../core/data.js'
import { hear } from '../core/host.js'
import { flip, play } from '../core/motion.js'
import { clock, pct, when } from '../core/format.js'
import { pageHead } from '../ui/controls.js'
import { champIcon, augIcon, itemIcon } from '../ui/things.js'
import { face, myGames, said, score, tell, time, trail } from '../ui/games.js'

const PAGE = 40, FEW = 6     // 一次列幾場；英雄那欄先列幾位
const ENOUGH = 30            // 滿這麼多場才寫勝率，不把幾場的運氣講成結論

/** 一欄勝敗：中間同一條線，右邊一格是贏一場、左邊一格是輸一場。 */
function tally(title, look, choose) {
  const rows = h('div', { class: 'tally-rows' }), nodes = new Map()
  const more = h('button', { class: 'btn quiet more', type: 'button', onClick: () => { open = !open; draw() } })
  const el = h('section', { class: 'tally' }, h('h2', null, title), rows, more)
  let groups = [], chosen = null, open = false

  const row = key => {
    const lost = h('i', { class: 'lost' }), won = h('i', { class: 'won' }), say = h('span', { class: 'num tally-say' })
    const node = h('button', { class: 'tally-row', type: 'button', onClick: () => choose(key) }, look(key), h('span', { class: 'tally-cells' }, lost, won), say)
    node.set = g => {
      lost.style.setProperty('--n', g.lost); won.style.setProperty('--n', g.won)
      const known = g.won + g.lost
      say.replaceChildren(tell(g), known >= ENOUGH ? h('b', null, `${pct(g.won / known, 0)}%`) : '')
      node.setAttribute('aria-pressed', key === chosen)
    }
    return node
  }
  function draw() {
    const list = open ? groups : groups.slice(0, FEW)
    if (chosen && !list.some(g => g.key === chosen)) list.push(...groups.filter(g => g.key === chosen))
    rows.style.setProperty('--most', Math.max(1, ...groups.map(g => Math.max(g.won, g.lost))))
    flip(rows, () => arrange(rows, list.map(g => {
      if (!nodes.has(g.key)) nodes.set(g.key, row(g.key))
      nodes.get(g.key).set(g)
      return nodes.get(g.key)
    })))
    more.hidden = groups.length <= FEW
    more.textContent = open ? '收起來' : `還有 ${groups.length - FEW} 位`
    el.classList.toggle('picked', !!chosen)
  }
  el.update = (games, by, now) => {
    const found = new Map()
    for (const g of games) if (g[by] && g.result !== 'remake') found.set(g[by], [...found.get(g[by]) ?? [], g])
    groups = [...found].map(([key, list]) => ({ key, games: list.length, ...score(list) })).sort((a, b) => b.games - a.games || b.won - a.won)
    chosen = now
    draw()
  }
  return el
}

export default async function games() {
  const [champions, augments, items, styles, first] = await Promise.all([res('champions'), res('augments'), res('items'), res('archetypes').catch(() => ({})), myGames()])
  let all = first, champion = null, style = null, shown = PAGE
  const nodes = new Map(), days = new Map()

  const total = h('span', { class: 'num games-total' })
  const line = trail(champions, styles, g => find(g.id))
  const heroes = tally('常玩的英雄', id => [h('span', { class: 'ico' }, face(champions, id, 30)), h('span', { class: 'tally-name' }, champions[id]?.name ?? '')], id => pick({ champion: id }))
  const ways = tally('流派', key => h('span', { class: 'tally-name' }, styles[key]?.name ?? key), key => pick({ style: key }))
  const list = h('div', { class: 'games-list' }), more = h('button', { class: 'btn quiet more', type: 'button', onClick: () => { shown += PAGE; draw() } })
  const none = h('p', { class: 'games-none' })
  const el = h('div', { class: 'page games' }, pageHead('戰績', total), line, none, h('div', { class: 'tallies' }, heroes, ways), list, more)

  const some = g => (!champion || g.champion === champion) && (!style || g.style === style)
  function pick(next) {
    if ('champion' in next) champion = champion === next.champion ? null : next.champion
    if ('style' in next) style = style === next.style ? null : next.style
    shown = PAGE
    draw()
  }

  const icons = (make, table, ids) => ids.map(id => table[id] ? make(table, id, 32) : null)
  function row(g) {
    const node = h('div', { class: 'game', id: `game-${g.id}`, data: { result: g.result ?? '' } },
      h('b', { class: 'game-said' }, said(g)),
      champions[g.champion] ? champIcon(champions, g.champion, 40) : h('span', { class: 'ico missing' }),
      h('span', { class: 'game-name' }, h('span', null, champions[g.champion]?.name ?? ''), h('small', null, styles[g.style]?.name ?? '')),
      h('span', { class: 'game-augs' }, icons(augIcon, augments, g.augments)),
      h('span', { class: 'game-items' }, icons(itemIcon, items, g.items)),
      h('span', { class: 'num game-length' }, g.length ? clock(g.length) : ''),
      h('span', { class: 'num game-time' }, time(g.at)))
    return node
  }

  function draw() {
    if (!all.some(some)) champion = style = null   // 篩到的都刪光了
    const seen = all.filter(some)
    total.textContent = all.length ? tell(score(seen)) : ''
    line.update(seen)
    heroes.update(all.filter(g => !style || g.style === style), 'champion', champion)
    ways.update(all.filter(g => !champion || g.champion === champion), 'style', style)
    el.classList.toggle('bare', !all.length)
    none.textContent = all.length ? '' : '打完一場，就會記在這條線上。'

    const next = []
    for (const g of seen.slice(0, shown)) {
      const day = when(g.at)
      if (!days.has(day)) days.set(day, h('h2', { class: 'games-day' }, day))
      if (!next.includes(days.get(day))) next.push(days.get(day))
      const drawn = JSON.stringify(g)   // 流派可能打完才補上
      if (nodes.get(g.id)?.drawn !== drawn) nodes.set(g.id, Object.assign(row(g), { drawn }))
      next.push(nodes.get(g.id))
    }
    flip(list, () => arrange(list, next))
    more.hidden = seen.length <= shown
    more.textContent = `再顯示 ${Math.min(PAGE, seen.length - shown)} 場，還有 ${seen.length - shown} 場`
  }

  function find(id) {
    const at = all.filter(some).findIndex(g => g.id === id)
    if (at < 0) return
    if (at >= shown) { shown = at + PAGE; draw() }
    const node = nodes.get(id)
    node.scrollIntoView({ block: 'center', behavior: 'smooth' })
    play(node, [{ background: 'var(--sink)' }, { background: 'var(--sink)', offset: .6 }, {}], 1600)
  }

  draw()
  const off = hear('games', async () => { all = await myGames(); draw() })
  const entered = () => {
    const focus = Number(history.state?.focus)
    if (!focus) return
    history.replaceState({ ...history.state, focus: null }, '')
    find(focus)
  }
  return { el, entered, dispose: off }
}
