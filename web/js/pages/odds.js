// 海克斯機率：四次選擇畫成一條河，寬度就是機率。點一段，後面整條河重算。
import { h } from '../core/dom.js'
import { stats } from '../core/data.js'
import { segmented, section, RARITY } from '../ui/controls.js'
import { pct } from '../core/format.js'
import { roll } from '../core/motion.js'

const KINDS = ['prismatic', 'gold', 'silver']
const H = 340, GAP = 16, BAR = 8, USABLE = H - GAP * 2, LABEL = 26
const NS = 'http://www.w3.org/2000/svg'
const svg = (tag, attrs) => { const e = document.createElementNS(NS, tag); for (const k in attrs) e.setAttribute(k, attrs[k]); return e }

export default async function odds() {
  const d = await stats('augment-rarity')
  const all = d.sequences.rows
  const picks = [null, null, null, null]

  const canvas = svg('svg', { class: 'river', height: H, 'aria-hidden': 'true' })
  const defs = svg('defs', {})
  for (const a of KINDS) for (const b of KINDS) {
    const g = svg('linearGradient', { id: `flow-${a}-${b}`, gradientUnits: 'objectBoundingBox' })
    g.append(svg('stop', { offset: 0, class: `s-${a}` }), svg('stop', { offset: 1, class: `s-${b}` }))
    defs.append(g)
  }
  canvas.append(defs)
  const flows = [0, 1, 2].map(() => KINDS.map(a => KINDS.map(b => { const p = svg('path', { fill: `url(#flow-${a}-${b})`, class: 'flow' }); canvas.append(p); return p })))
  const bars = [0, 1, 2, 3].map(() => KINDS.map(k => { const r = svg('rect', { width: BAR, rx: 2, class: `bank ${k}` }); canvas.append(r); return r }))
  const tags = [0, 1, 2, 3].map(i => KINDS.map(k => {
    const n = h('b', { class: 'num' })
    const b = h('button', { type: 'button', class: 'mouth', data: { at: `${i}${k}` }, onClick: () => choose(i, picks[i] === k ? null : k) }, h('span', null, RARITY[k]), n)
    b.n = n
    return b
  }))
  const heads = [0, 1, 2, 3].map(i => segmented({
    label: `第 ${i + 1} 次拿到`, compact: true, value: '', onChange: v => choose(i, v || null, true),
    options: [{ value: '', label: '都算' }, ...[...KINDS].reverse().map(k => ({ value: k, label: RARITY[k] }))],
  }))
  const stage = h('div', { class: 'river-stage', style: { height: `${H}px` } }, canvas, tags)
  const say = h('p', { class: 'river-say', 'aria-live': 'polite' })
  const list = h('div', { class: 'runs' })
  const clear = h('button', { class: 'btn quiet', type: 'button', hidden: true, onClick: () => { picks.fill(null); heads.forEach(x => x.set('')); draw() } }, '全部清掉')

  function choose(i, k, fromHead) { picks[i] = k; if (!fromHead) heads[i].set(k || ''); draw() }

  function draw(instant) {
    const width = stage.clientWidth
    if (!width) return
    const rows = all.filter(r => picks.every((p, i) => !p || r.rarities[i] === p))
    const total = rows.reduce((a, r) => a + r.sampleCount, 0) || 1
    const share = [0, 1, 2, 3].map(i => KINDS.map(k => rows.reduce((a, r) => a + (r.rarities[i] === k ? r.sampleCount : 0), 0) / total))
    const x = i => i * width / 4
    const top = share.map(s => { let y = 0; return s.map(v => { const t = y; y += v * USABLE + GAP; return t }) })
    canvas.setAttribute('width', width)
    canvas.classList.toggle('now', !!instant)
    for (let i = 0; i < 4; i++) {
      let floor = -Infinity // 標籤太擠時往下推，不要疊在一起
      KINDS.forEach((k, a) => {
        const height = share[i][a] * USABLE, bar = bars[i][a], tag = tags[i][a]
        bar.setAttribute('x', x(i)); bar.style.y = `${top[i][a]}px`; bar.style.height = `${height}px`
        const y = Math.min(H - LABEL * (3 - a), Math.max(floor, top[i][a] + height / 2 - LABEL / 2))
        floor = y + LABEL
        tag.style.transform = `translate(${x(i) + BAR + 4}px, ${y}px)`
        tag.classList.toggle('gone', share[i][a] < .0005)
        tag.classList.toggle('on', picks[i] === k)
        tag.setAttribute('aria-label', `第 ${i + 1} 次是${RARITY[k]}，機率 ${pct(share[i][a])}%`)
        roll(tag.n, share[i][a], v => `${pct(v)}%`)
      })
    }
    for (let i = 0; i < 3; i++) {
      const out = [...top[i]], into = [...top[i + 1]], x0 = x(i) + BAR, x1 = x(i + 1), mid = (x0 + x1) / 2
      KINDS.forEach((a, ai) => KINDS.forEach((b, bi) => {
        const t = rows.reduce((n, r) => n + (r.rarities[i] === a && r.rarities[i + 1] === b ? r.sampleCount : 0), 0) / total * USABLE
        const y0 = out[ai], y1 = into[bi]
        out[ai] += t; into[bi] += t
        flows[i][ai][bi].style.setProperty('d', `path("M ${x0} ${y0} C ${mid} ${y0} ${mid} ${y1} ${x1} ${y1} L ${x1} ${y1 + t} C ${mid} ${y1 + t} ${mid} ${y0 + t} ${x0} ${y0 + t} Z")`)
      }))
    }
    const known = picks.filter(Boolean).length, last = picks.findLastIndex(Boolean), after = picks.findIndex((p, i) => !p && i > last), next = after >= 0 ? after : picks.findIndex(p => !p)
    clear.hidden = !known
    if (next < 0) say.replaceChildren('這一組四次的機率是 ', h('b', { class: 'num' }, `${pct(total / d.sequences.sampleCount)}%`), '。')
    else {
      const best = share[next].indexOf(Math.max(...share[next]))
      say.replaceChildren(known ? '照你選的條件，' : '還沒選條件。平均來說，', `第 ${next + 1} 次最可能是`, h('b', null, RARITY[KINDS[best]]), '，機率 ', h('b', { class: 'num' }, `${pct(share[next][best])}%`), '。')
    }
    const runs = [...rows].sort((a, b) => b.sampleCount - a.sampleCount).slice(0, 8), max = runs[0]?.sampleCount || 1
    list.replaceChildren(...runs.map(r => h('div', { class: 'run' },
      h('span', { class: 'run-dots', 'aria-hidden': 'true' }, r.rarities.map(k => h('i', { class: `gem ${k}` }))),
      h('span', { class: 'run-names' }, r.rarities.map(k => RARITY[k]).join('　')),
      h('i', { class: 'run-bar', 'aria-hidden': 'true' }, h('i', { style: { transform: `scaleX(${r.sampleCount / max})` } })),
      h('b', { class: 'num' }, `${pct(r.sampleCount / total)}%`))))
  }
  const ro = new ResizeObserver(() => draw(true))
  ro.observe(stage)

  const mix = row => h('span', { class: 'mix' }, KINDS.map(n => {
    const p = row.next.find(x => x.rarity === n).probability
    return h('i', { class: n, style: { flex: String(p) }, title: `${RARITY[n]} ${pct(p)}%` }, p > .1 ? h('b', { class: 'num' }, pct(p, 0)) : null)
  }))
  const table = h('table', { class: 'plain' },
    h('thead', null, h('tr', null, h('th', null, '這一次拿到'), [1, 2, 3].map(n => h('th', null, `第 ${n} 次之後，下一次是`)))),
    h('tbody', null, KINDS.map(k => h('tr', null, h('th', null, h('i', { class: `gem ${k}` }), RARITY[k]),
      ['1-2', '2-3', '3-4'].map(t => h('td', null, mix(d.transitions[t].rows.find(r => r.rarity === k))))))))

  const el = h('div', { class: 'page odds' },
    h('h1', null, '下一次會是什麼'),

    h('div', { class: 'river-heads' }, heads.map((s, i) => h('div', null, h('h2', null, `第 ${i + 1} 次`), s))),
    stage, h('div', { class: 'river-foot' }, say, clear),
    section('runs', '最常見的四次組合', null, list),
    section('next', '前一次影響下一次', null, table))
  return { el, entered: () => draw(true), dispose: () => ro.disconnect() }
}
