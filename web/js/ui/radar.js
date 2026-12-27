// 雷達圖：亮的那一圈是大家，超出去的塗藍、不夠的塗橘。字越大，這種職業越看重；最看重的在正上方。
import { h } from '../core/dom.js'
import { play } from '../core/motion.js'
import { beaten, vector } from './own.js'

const R = 132, LEAST = .04   // 外圈多大；再差也離中間這麼遠，看得到那一點
let uid = 0
/** axes：[{ name, weight, place }]。place 都是 null 就只畫空的框，等大家的平均 */
export function radar(axes) {
  const id = `radar${++uid}`, n = axes.length, known = axes.every(a => a.place != null)
  const spot = (i, r) => { const a = (-90 + i * 360 / n) * Math.PI / 180; return [r * R * Math.cos(a), r * R * Math.sin(a)] }
  const path = of => 'M' + axes.map((a, i) => spot(i, of(a)).map(v => v.toFixed(2)).join()).join('L') + 'Z', shape = (cls, d, props) => vector('path', { class: `radar-${cls}`, d, ...props })
  const half = path(() => .5), mine = path(a => Math.max(LEAST, a.place)), FIELD = 'M-400,-400H400V400H-400Z'
  const parts = known ? {
    body: shape('body', mine, { 'clip-path': `url(#${id}in)` }), under: shape('under', half + mine, { 'fill-rule': 'evenodd', 'clip-path': `url(#${id}in)` }),
    over: shape('over', mine, { 'clip-path': `url(#${id}out)` }), edge: shape('edge', mine),
  } : {}
  const dots = known ? axes.map((a, i) => { const [cx, cy] = spot(i, Math.max(LEAST, a.place)); return vector('circle', { class: 'radar-dot', cx, cy, r: a.weight ? 4.5 : 3 }) }) : []
  const names = axes.map((a, i) => {
    const [x, y] = spot(i, 1), mid = Math.abs(x) < 4, size = 13 + a.weight * 22, dy = y < -R * .9 ? -14 : y > R * .9 ? 12 + size * .8 : y * .06 + size * .35
    return vector('text', { class: `radar-name${a.weight ? '' : ' aside'}`, x: mid ? x : x * 1.09, y: y + dy, 'text-anchor': mid ? 'middle' : x > 0 ? 'start' : 'end', style: `font-size:${size}px` }, a.name, ...known ? [vector('tspan', { class: 'num', dx: 6 }, `${beaten(a.place)}%`)] : [])
  })
  const [lx, ly] = spot(.5, .5 * Math.cos(Math.PI / n))
  const svg = vector('svg', { viewBox: '-214 -186 428 372', class: 'radar', role: 'img', 'aria-label': known ? axes.map(a => `${a.name}贏過 ${beaten(a.place)}%`).join('，') : '還沒拿到大家的平均' },
    vector('defs', {}, vector('clipPath', { id: `${id}out` }, vector('path', { d: FIELD + half, 'clip-rule': 'evenodd' })), vector('clipPath', { id: `${id}in` }, vector('path', { d: half }))),
    shape('full', path(() => 1)), ...axes.map((_, i) => { const [x2, y2] = spot(i, 1); return vector('line', { class: 'radar-spoke', x2, y2 }) }),
    ...known ? [parts.body, parts.under, parts.over] : [], shape('half', half), ...known ? [parts.edge] : [], ...dots, ...names, vector('text', { class: 'radar-mid', x: lx + 5, y: ly - 4 }, '大家'))
  /** 從大家那一圈長成自己的樣子 */
  const enter = wait => {
    if (!known) return
    const d = v => `path("${v}")`
    for (const [key, a, z] of [['body', half, mine], ['under', half + half, half + mine], ['over', half, mine], ['edge', half, mine]]) play(parts[key], [{ d: d(a) }, { d: d(z) }], 900, wait)
    dots.forEach((dot, i) => { const [x, y] = spot(i, .5), [mx, my] = spot(i, Math.max(LEAST, axes[i].place)); play(dot, [{ transform: `translate(${x - mx}px, ${y - my}px)` }, { transform: 'none' }], 900, wait) })
    names.forEach((name, i) => play(name, [{ opacity: 0 }, { opacity: 1 }], 420, wait + 180 + i * 60))
  }
  return Object.assign(h('div', { class: 'radar-box' }, svg), { enter })
}
