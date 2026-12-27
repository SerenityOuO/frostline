// 生涯：打過的全部合起來。左邊一圈是每種職業玩了幾成，中間是每種職業打得怎樣，右邊是平均和一路下來的走勢。
// 下面一位英雄一列，每一項贏過幾 % 用顏色看：越藍贏過越多人，越橘越少。按職業只看那一種，按英雄看他的分析。
import { arrange, h } from '../core/dom.js'
import { hear } from '../core/host.js'
import { go } from '../core/router.js'
import { flip, play } from '../core/motion.js'
import { pct } from '../core/format.js'
import { kda, tell } from '../ui/games.js'
import { badge, beaten, cameFrom, follow, grade, roleMark, tabs, tie, untie, vector } from '../ui/own.js'
import { AXES, book, career } from '../ui/stand.js'
import { tooltip } from '../ui/tooltip.js'

const one = v => v.toFixed(1), share = v => `${pct(v, 0)}%`, sum = (games, f) => games.reduce((n, g) => n + f(g.score), 0)
// 名字、好幾場的平均、怎麼寫、往上是比較好還是比較差
const MEANS = [
  ['KDA', kda, v => v.toFixed(2), 1], ['擊殺', games => sum(games, s => s.kills) / games.length, one, 1],
  ['陣亡', games => sum(games, s => s.deaths) / games.length, one, -1], ['助攻', games => sum(games, s => s.assists) / games.length, one, 1],
  ['傷害占整隊', games => sum(games, s => s.damage) / sum(games, s => s.teamDamage), share, 1], ['參團', games => sum(games, s => s.kills + s.assists) / Math.max(1, sum(games, s => s.teamKills)), share, 1],
]

/** 一圈照比例切開，中間寫字 */
function ring(kinds, say) {
  const THICK = 13, svg = vector('svg', { viewBox: '0 0 100 100', 'aria-hidden': 'true' }), seen = kinds.filter(k => k.part), gap = seen.length > 1 ? .6 : 0
  const arc = (cls, from, long) => { const c = vector('circle', { class: cls, cx: 50, cy: 50, r: 50 - THICK / 2, 'stroke-width': THICK, pathLength: 100 }); c.style.strokeDasharray = `${long} 100`; c.style.strokeDashoffset = -from; svg.append(c); return c }
  arc('ring-room', 0, 100)
  let at = 0
  const arcs = seen.map(k => { const long = k.part * 100, c = arc(`tone${kinds.indexOf(k)}`, at + gap / 2, Math.max(.2, long - gap)); at += long; return Object.assign(c, { role: k.role }) })
  return Object.assign(h('div', { class: 'ring' }, svg, say), { arcs, enter: () => { for (const c of arcs) play(c, [{ strokeDasharray: '0 100', strokeDashoffset: 0 }, { strokeDasharray: c.style.strokeDasharray, strokeDashoffset: c.style.strokeDashoffset }], 900, 80) } })
}

/** 一路下來的走勢：每一點是連著幾場的平均，虛線是全部的平均。打得再多也只畫三十點，不會密密麻麻 */
function spark(games, of, better) {
  if (games.length < 8) return null
  const wide = Math.max(5, Math.round(games.length / 8)), spots = Math.min(30, games.length - wide), all = of(games)
  const run = Array.from({ length: spots + 1 }, (_, i) => { const from = Math.round((games.length - wide) * i / spots); return of(games.slice(from, from + wide)) })
  const low = Math.min(...run, all), high = Math.max(...run, all), x = i => 2 + i / spots * 95, y = v => 4 + (1 - (v - low) / (high - low || 1)) * 24
  const line = vector('path', { class: 'spark-run', d: 'M' + run.map((v, i) => `${x(i).toFixed(1)},${y(v).toFixed(1)}`).join('L') })
  const svg = vector('svg', { viewBox: '0 0 100 32', class: 'spark', preserveAspectRatio: 'none', 'aria-hidden': 'true' }, vector('path', { class: 'spark-mid', d: `M0,${y(all)}H100` }), line)
  const end = h('i', { class: (run.at(-1) - all) * better >= 0 ? 'up' : 'down', style: { '--x': `${x(spots)}%`, '--y': `${y(run.at(-1)) / 32 * 100}%` } })
  return Object.assign(h('span', { class: 'spark-box' }, svg, end), { enter: wait => { play(svg, [{ clipPath: 'inset(-6px 100% -6px 0)' }, { clipPath: 'inset(-6px -6px -6px 0)' }], 900, wait); play(end, [{ opacity: 0, scale: 0 }, { opacity: 0, scale: 0, offset: .5 }, { opacity: 1, scale: 1 }], 900, wait) } })
}

/** 一格：越藍贏過越多人，越橘越少，沒有顏色就是中間。這種職業不看的那幾項不上色 */
function cell(a) {
  if (!a) return h('span', { class: 'heat', role: 'cell' })
  const far = Math.round(Math.abs(a.place - .5) * 148), el = h('span', { class: `heat${a.weight ? '' : ' aside'}`, role: 'cell', style: a.weight ? { '--h': `var(${a.place < .5 ? '--loss' : '--gain'})`, '--m': `${far}%` } : null }, beaten(a.place))
  return tooltip(el, () => [h('strong', null, a.full), h('p', { class: 'num' }, `你 ${a.say(a.mine)}，大家 ${a.say(a.usual)}`), h('p', { class: 'num' }, `贏過 ${beaten(a.place)}%`)])
}

export default async function page() {
  const b = await book()
  let all = career(b), { only = null, sort = { key: 'games', dir: 1 } } = history.state?.heats ?? {}, nest = null
  /** 記在這一頁的紀錄上：看完一位英雄再返回、換分頁再換回來，還是剛剛排的樣子 */
  const again = () => { history.replaceState({ ...history.state, heats: { only, sort } }, ''); draw() }
  const told = all.told.filter(g => g.score.teamDamage).reverse()   // 由舊到新

  // ── 最上面：職業、平均 ──
  const circle = ring(all.kinds, h('div', { class: 'ring-say' }, h('p', { class: 'form-rate won-part' }, h('b', { class: 'num' }, Math.round(all.won / Math.max(1, all.all.length) * 100)), h('small', null, '%')), h('span', { class: 'num' }, tell(all))))
  const kinds = all.kinds.map((k, i) => h('button', { class: `kin-row tone${i}`, type: 'button', disabled: !k.games, onClick: () => { only = only === k.role ? null : k.role; again() } },
    h('i', { class: 'swatch' }), roleMark(b.roles, k.role), h('span', null, b.roles[k.role].name), h('b', { class: 'num' }, k.part && k.part < .005 ? '<1%' : share(k.part)), h('span', { class: 'num' }, k.games ? tell(k) : '沒玩過'), h('span', { class: 'kin-mark' })))
  const means = told.length ? MEANS.map(([name, of, say, better]) => { const line = spark(told, of, better); return Object.assign(h('div', { class: 'mean' }, h('span', null, name), h('b', { class: 'num' }, say(of(name === 'KDA' ? all.told : told))), line), { line }) }) : []

  // ── 每一位英雄 ──
  const COLUMNS = [['games', '場', c => c.games.length], ['kda', 'KDA', c => c.kda], ['all', '綜合', c => c.stand?.place], ...Object.entries(AXES).map(([key, a]) => [key, a.name, c => c.stand?.axes.find(x => x.key === key).place])]
  const rows = new Map(), body = h('div', { class: 'rt-body', role: 'rowgroup' })
  const heads = [0, 1].map(() => h('div', { class: 'rt-head', role: 'row' }, h('h2', { role: 'columnheader' }, '每一位英雄'), COLUMNS.map(([key, label]) => h('button', { class: 'rt-sort', type: 'button', role: 'columnheader', data: { key }, onClick: () => { sort = { key, dir: sort.key === key ? -sort.dir : 1 }; again() } }, label))))
  const table = h('section', { class: 'rt pair heats', role: 'table', 'aria-label': '每一位英雄' }, heads, h('div', { class: 'rt-main' }, body))
  function row(c) {
    if (!rows.has(c.id)) {
      const icon = badge(b.champions, c.id, 34)
      rows.set(c.id, Object.assign(h('a', { class: 'rt-row', role: 'row', href: `#/mine/${c.id}`, onClick: e => { if (e.ctrlKey || e.metaKey) return; e.preventDefault(); go(`/mine/${c.id}`, { shared: icon }) } },
        h('span', { class: 'rt-name', role: 'cell' }, icon, h('span', { class: 'label' }, h('span', null, c.name))), h('span', { class: 'num', role: 'cell' }, c.games.length), h('span', { class: 'num', role: 'cell' }, c.kda?.toFixed(2) ?? ''), h('span', { role: 'cell' }), Object.keys(AXES).map(() => cell(null))), { icon }))
    }
    const node = rows.get(c.id)
    if (c.stand && !node.told) {   // 大家的平均到了，把這一列填上
      node.told = true
      const marks = [h('span', { class: 'heat-all', role: 'cell' }, grade(c.stand.place)), ...Object.keys(AXES).map(key => cell(c.stand.axes.find(a => a.key === key)))]
      marks.forEach((m, i) => { node.children[3 + i].replaceWith(m); if (node.isConnected) play(m, [{ opacity: 0, transform: 'scale(.4)' }, { opacity: 1, transform: 'none' }], 380, i * 34) })
    }
    return node
  }
  function draw() {
    const of = COLUMNS.find(([key]) => key === sort.key)[2], some = all.list.filter(c => !only || c.role === only).sort((x, y) => ((of(y) ?? -1) - (of(x) ?? -1)) * sort.dir)
    all.kinds.forEach((k, i) => {
      const node = kinds[i], at = node.lastChild, now = k.place == null ? '' : String(beaten(k.place))
      node.setAttribute('aria-pressed', only === k.role)
      if (at.dataset.t !== now) { at.dataset.t = now; at.replaceChildren(...now ? [grade(k.place)] : []) }
    })
    for (const c of circle.arcs) c.classList.toggle('dim', !!only && c.role !== only)
    for (const n of table.querySelectorAll('.rt-sort')) n.setAttribute('aria-sort', n.dataset.key !== sort.key ? 'none' : sort.dir > 0 ? 'descending' : 'ascending')
    body.style.setProperty('--half', Math.ceil(some.length / 2))
    table.classList.toggle('lone', some.length < 2)
    const change = () => arrange(body, some.map(row))
    body.isConnected ? flip(body, change) : change()
  }
  draw()
  const el = h('div', { class: 'page own career' }, tabs('/career'), all.all.length ? [h('section', { class: 'overall' }, circle, h('div', { class: 'kin-rows' }, kinds), h('div', { class: 'means' }, means)), table] : h('p', { class: 'games-none' }, '打完一場，就會算在這裡。'))

  const offs = [follow(b), hear('norms', async () => { await b.again(); all = career(b); draw() })]
  const icons = () => [...body.children].slice(0, 12).map(n => n.icon)
  return {
    el, dispose: () => { for (const off of offs) off() }, home: () => (nest = cameFrom(el)), meet: was => tie(was, el, icons()),
    entered: moved => {
      untie(el, moved)
      if (nest) return
      circle.enter()
      kinds.forEach((n, i) => play(n, [{ opacity: 0, transform: 'translateX(-14px)' }, { opacity: 1, transform: 'none' }], 420, 120 + i * 45))
      means.forEach((n, i) => { play(n, [{ opacity: 0, transform: 'translateY(14px)' }, { opacity: 1, transform: 'none' }], 420, 160 + i * 45); n.line?.enter(220 + i * 60) })
      for (const [i, n] of [...body.children].slice(0, 30).entries()) for (const [k, x] of [...n.children].slice(1).entries()) play(x, [{ opacity: 0, transform: 'scale(.4)' }, { opacity: 1, transform: 'none' }], 380, 240 + i % 15 * 26 + k * 30)
    },
  }
}
