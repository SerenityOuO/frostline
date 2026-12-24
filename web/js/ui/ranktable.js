// 排行表：整張表共用一條基準線，每一列是一個偏離基準線的點，橫鬚是 95% 誤差。
import { h } from '../core/dom.js'
import { flip, roll } from '../core/motion.js'
import { pct, halfWidth } from '../core/format.js'

// 依資料挑刻度：讓大部分的點剛好用滿寬度，超出的貼邊並標箭頭
export function niceDomain(devs) {
  const a = devs.map(Math.abs).sort((x, y) => x - y)
  const most = a[Math.floor(a.length * .97)] || .05
  const q = a.findLast(v => v <= most * 1.8) || most   // 比大家差很多的那一兩個不要把其他人擠成一團，它們超出去、畫成箭頭
  return [.02, .03, .05, .08, .1, .12, .15, .2, .3].find(s => s >= q) || .3
}

/* columns: [{ key, label, width, value:row=>number, format, sort:'desc'|'asc', class, wide }]，wide 是視窗夠寬才列的欄
   baseOf：每一列有自己的基準時用（例如「這位英雄平常的勝率」），線仍然畫在同一個位置。
   pair：很長的表，全螢幕時排成左右兩半（wide.css），所以表頭和基準線各準備兩份，平常第二份收著。 */
export function rankTable({ label, columns, name, baseline, baseOf, ranked = true, winRate = r => r.winRate, samples = r => r.sampleCount, keyOf, sortKey, limit = 40, pair = false, empty = '沒有符合條件的項目。' }) {
  const halves = pair ? [0, 1] : [0]
  const body = h('div', { class: 'rt-body', role: 'rowgroup' })
  const guides = halves.map(() => h('div', { class: 'rt-guide', 'aria-hidden': 'true' }, h('i', { class: 'frostline' })))
  const axes = halves.map(() => h('div', { class: 'rt-axis' }))
  const more = h('button', { class: 'btn quiet more', type: 'button', onClick: () => { shown += 60; draw(true) } })
  const none = h('p', { class: 'note', hidden: true }, empty)
  let sort = { key: sortKey, dir: 1 }
  let rows = [], base = baseline, domain = .1, shown = limit
  const nodes = new Map()
  const from = row => (baseOf ? baseOf(row) : base.value)
  const HALF = '30px minmax(212px, 1.5fr)'
  const template = (list, first = '36px minmax(196px, 1.2fr)', each = '62px') => [first, 'minmax(96px, 1.7fr)', ...list.map(c => c.width || each)].join(' ')

  const heads = axes.map(axis => h('div', { class: 'rt-head', role: 'row' },
    h('span'), h('span', { class: 'rt-label', role: 'columnheader' }, label), axis,
    columns.map(c => h('button', {
      class: `rt-sort${c.wide ? ' wide' : ''}`, type: 'button', role: 'columnheader', data: { key: c.key },
      onClick: () => { sort = { key: c.key, dir: sort.key === c.key ? -sort.dir : 1 }; draw() },
    }, c.label))))
  const el = h('div', { class: `rt${pair ? ' pair' : ''}`, role: 'table', 'aria-label': label, style: { '--cols': template(columns), '--cols-few': template(columns.filter(c => !c.wide)), ...(pair && { '--cols-half': template(columns, HALF, '54px'), '--cols-half-few': template(columns.filter(c => !c.wide), HALF, '54px') }) } }, heads, h('div', { class: 'rt-main' }, guides, body), none, more)

  function node(row) {
    const k = keyOf(row)
    let n = nodes.get(k)
    if (n) return n
    const plot = h('div', { class: 'dev', role: 'cell' }, h('i', { class: 'ci' }), h('i', { class: 'stem' }), h('i', { class: 'pt' }, h('b')))
    const cells = columns.map(c => h('span', { class: `num ${c.class || ''}${c.wide ? ' wide' : ''}`, role: 'cell' }))
    const rank = h('span', { class: 'num rt-rank', role: 'cell' })
    const { tag = 'div', attrs = {}, kids, setup } = name(row)
    const el = h(tag, { class: 'rt-row', role: 'row', ...attrs }, rank, h('div', { class: 'rt-name', role: 'cell' }, kids), plot, cells)
    setup?.(el)
    n = { el, plot, cells, rank, row }
    nodes.set(k, n)
    return n
  }
  // 同一個項目換了一份數字（例如換「第幾次選」），評級和小字也會變。沒變的節點要留著：圖示是換頁動畫的銜接點
  function rename(n, row) {
    if (n.row === row) return
    n.row = row
    const box = n.el.querySelector('.rt-name'), old = [...box.childNodes], next = [...h('div', null, name(row).kids).childNodes]
    if (old.length !== next.length || old.some((kid, i) => !kid.isEqualNode(next[i]))) box.replaceChildren(...next.map((kid, i) => (old[i]?.isEqualNode(kid) ? old[i] : kid)))
  }
  function paint(n, row, i) {
    rename(n, row)
    const w = winRate(row), dev = w - from(row), hw = halfWidth(w, samples(row))
    const v = Math.max(-1, Math.min(1, dev / domain)), e = Math.min(1, hw / domain)
    n.plot.style.setProperty('--v', v.toFixed(4))
    n.plot.style.setProperty('--e', e.toFixed(4))
    n.plot.className = `dev ${dev >= 0 ? 'up' : 'down'}${hw > Math.max(Math.abs(dev), .005) ? ' weak' : ''}${Math.abs(dev) > domain ? ' over' : ''}`
    n.plot.setAttribute('aria-label', `勝率 ${pct(w)}%，誤差正負 ${pct(hw)}%`)
    n.rank.textContent = ranked ? i + 1 : ''
    columns.forEach((c, j) => roll(n.cells[j], c.value(row), c.format))
  }
  function order(list) {
    const c = columns.find(x => x.key === sort.key)
    if (!c) return list
    const s = sort.dir * (c.sort === 'asc' ? 1 : -1)
    return [...list].sort((a, b) => ((c.value(a) ?? -Infinity) - (c.value(b) ?? -Infinity)) * s)
  }
  function drawAxis() {
    const step = domain <= .03 ? .01 : domain <= .05 ? .025 : domain <= .1 ? .05 : .1
    const ticks = []
    for (let t = step; t <= domain + 1e-9; t += step) ticks.push(-t, t)
    for (const axis of axes) axis.replaceChildren(
      ...ticks.map(t => h('span', { class: 'num tick', style: { '--v': (t / domain).toFixed(4) } }, `${t > 0 ? '+' : '−'}${+(Math.abs(t) * 100).toFixed(1)}`)),
      h('span', { class: 'rt-base' }, base.label, base.value == null ? null : h('b', { class: 'num' }, pct(base.value))))
  }
  function draw(grow = false) {
    const list = order(rows).slice(0, shown)
    const change = () => {
      body.replaceChildren(...list.map(r => node(r).el))
      list.forEach((r, i) => paint(node(r), r, i))
      body.style.setProperty('--half', Math.ceil(list.length / 2))
    }
    grow || !el.isConnected ? change() : flip(body, change)
    for (const b of heads.flatMap(x => [...x.querySelectorAll('.rt-sort')])) {
      const on = b.dataset.key === sort.key
      b.setAttribute('aria-sort', on ? (sort.dir > 0 ? 'descending' : 'ascending') : 'none')
    }
    none.hidden = rows.length > 0
    for (const x of guides) x.hidden = rows.length === 0
    el.classList.toggle('lone', list.length < 2)   // 分兩半的表，右邊沒有東西時不留空的表頭
    more.hidden = rows.length <= shown
    more.textContent = `再顯示 ${Math.min(60, rows.length - shown)} 個，還有 ${rows.length - shown} 個`
  }
  el.update = (next, opts = {}) => {
    rows = next
    if (opts.baseline) base = opts.baseline
    if (!opts.keepDomain) domain = niceDomain(rows.filter(r => halfWidth(winRate(r), samples(r)) < .03).map(r => winRate(r) - from(r)))
    if (!opts.keepShown) shown = limit
    drawAxis(); draw()
  }
  return el
}
