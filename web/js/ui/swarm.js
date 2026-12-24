// 分布圖：每個頭像站在自己的勝率上，中間那條線是 50%。
import { h, img } from '../core/dom.js'
import { play, still } from '../core/motion.js'
import { pct } from '../core/format.js'

export function layout(items, width, size, [lo, hi]) {
  const gap = size + 2, g2 = gap * gap
  const pts = items.map(it => ({ ...it, x: (it.v - lo) / (hi - lo) * width, y: 0, free: [0], done: false }))
  // 每次都先放「能貼中線最近」的那一個，堆出來才會緊密、沒有破洞
  const best = p => { let b = Infinity; for (const y of p.free) if (Math.abs(y) < Math.abs(b)) b = y; return b }
  for (const p of pts) p.best = 0
  for (let n = 0; n < pts.length; n++) {
    let pick = null
    for (const p of pts) if (!p.done && (!pick || Math.abs(p.best) < Math.abs(pick.best))) pick = p
    pick.y = pick.best
    pick.done = true
    for (const q of pts) {
      if (q.done) continue
      const dx = q.x - pick.x
      if (Math.abs(dx) >= gap) continue
      const dy = Math.sqrt(g2 - dx * dx)
      q.walls = [...(q.walls || []), [pick.y - dy, pick.y + dy]]
      q.free = [0, ...q.walls.flat()].filter(y => q.walls.every(([t, u]) => y <= t + 1e-6 || y >= u - 1e-6))
      q.best = best(q)
    }
  }
  const top = Math.min(...pts.map(p => p.y)), bottom = Math.max(...pts.map(p => p.y))
  return { placed: pts, height: bottom - top + size, axis: -top + size / 2 }
}

// 挑「整張圖放得進 maxHeight」的最大頭像
function fit(items, width, maxHeight, domain) {
  for (let size = 42; size > 18; size -= 2) {
    const r = layout(items, width, size, domain)
    if (r.height <= maxHeight) return { size, ...r }
  }
  return { size: 18, ...layout(items, width, 18, domain) }
}

export function swarm({ items, maxHeight = 440, domain, describe, setup }) {
  const field = h('div', { class: 'swarm-field' })
  const axis = h('div', { class: 'swarm-axis', 'aria-hidden': 'true' })
  const el = h('div', { class: 'swarm' }, h('i', { class: 'frostline swarm-line', 'aria-hidden': 'true' }), field, axis)
  const nodes = new Map()
  for (const it of items) {
    const a = h('a', { class: 'mote', 'aria-label': describe(it) }, img(it.icon, 42))
    setup(a, it)
    nodes.set(it.id, a)
    field.append(a)
  }
  let last = 0, spots = null
  function place(moved) {
    const width = field.clientWidth
    if (!width || (moved !== true && Math.abs(width - last) < 1)) return
    const first = last === 0
    last = width
    const high = width > 1300 ? Math.max(maxHeight, innerHeight - 640) : maxHeight   // 全螢幕：下面還有空位就排大一點
    const { size, placed, height, axis: mid0 } = fit(items, width, high, domain)
    field.style.setProperty('--size', `${size}px`)
    field.style.height = `${height}px`
    const mid = (0.5 - domain[0]) / (domain[1] - domain[0]) * width
    el.style.setProperty('--mid', `${mid}px`)
    const now = new Map()
    for (const p of placed) {
      const n = nodes.get(p.id), y = mid0 + p.y, was = spots?.get(p.id)
      now.set(p.id, { x: p.x, y })
      n.style.left = `${p.x - size / 2}px`
      n.style.top = `${y - size / 2}px`
      if (moved === true && was && !still()) play(n, [{ transform: `translate(${was.x - p.x}px, ${was.y - y}px)` }, { transform: 'none' }], 900, Math.abs(p.x - mid) * .12)
      if (first && !still()) play(n, [{ transform: `translate(${mid - p.x}px, ${-p.y}px) scale(.4)`, opacity: 0 }, { transform: 'none', opacity: 1 }], 720, Math.abs(p.x - mid) * .35)
    }
    spots = now
    axis.replaceChildren()
    for (let t = Math.ceil(domain[0] * 50) / 50; t <= domain[1] + 1e-9; t += .02) {
      const x = (t - domain[0]) / (domain[1] - domain[0]) * width
      axis.append(h('span', { class: 'num' + (Math.abs(t - .5) < 1e-6 ? ' mid' : ''), style: { left: `${x}px` } }, pct(t, 0)))
    }
  }
  const ro = new ResizeObserver(place)
  ro.observe(field)
  el.move = value => { items = items.map(it => ({ ...it, v: value(it) ?? it.v })); for (const it of items) nodes.get(it.id).setAttribute('aria-label', describe(it)); place(true) }
  el.filter = keep => { for (const it of items) nodes.get(it.id).classList.toggle('dim', !keep(it)) }
  el.dispose = () => ro.disconnect()
  return el
}
