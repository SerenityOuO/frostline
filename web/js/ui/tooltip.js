import { h, img } from '../core/dom.js'
import { still, zoomed } from '../core/motion.js'

let tip, timer, turn = 0
export function closeTip() { turn++; clearTimeout(timer); tip?.hidePopover?.() }
function box() {
  if (!tip) { tip = h('div', { class: 'tip', role: 'tooltip', popover: 'manual' }); document.body.append(tip) }
  return tip
}
export function tooltip(el, content) {
  const open = () => {
    clearTimeout(timer)
    const mine = ++turn
    timer = setTimeout(async () => {
      const body = await content()
      if (!body || mine !== turn || !el.isConnected) return
      const t = box(), much = zoomed(el)   // 指的那一塊放大多少，提示框就跟著放大多少
      t.style.zoom = much
      t.replaceChildren(...[body].flat())
      t.showPopover?.()
      const r = el.getBoundingClientRect(), b = t.getBoundingClientRect(), gap = 10
      const x = Math.max(12, Math.min(innerWidth - b.width - 12, r.left + r.width / 2 - b.width / 2))
      const below = r.top - b.height - gap < 54
      t.style.left = `${x / much}px`
      t.style.top = `${(below ? Math.min(r.bottom + gap, innerHeight - b.height - 12) : r.top - b.height - gap) / much}px`
      if (!still()) t.animate([{ opacity: 0, transform: `translateY(${below ? -4 : 4}px)` }, { opacity: 1, transform: 'none' }], { duration: 160, easing: 'ease-out' })
    }, 120)
  }
  el.addEventListener('pointerenter', open)
  el.addEventListener('pointerleave', closeTip)
  el.addEventListener('focus', () => { if (el.matches(':focus-visible')) open() })
  el.addEventListener('blur', closeTip)
  el.addEventListener('click', closeTip)
  return el
}
// 遊戲說明文字：資料來源已經拆成一段一段的文字與圖示
export function rich(blocks = []) {
  return blocks.map(b => h('p', { class: b.role === 'rules' ? 'rule' : null }, (b.spans || []).map(s =>
    s.type === 'icon' ? h('img', { class: 'gi', src: `/api/img/${s.asset}`, alt: s.label || '', title: s.label || '', onError: e => e.target.replaceWith(s.label || '') })   // 夾在句子裡的，改寫成字
      : s.semantic ? h('b', null, s.text) : s.text)))
}
export const describe = (icon, name, sub, blocks) => () => [
  h('div', { class: 'tip-head' }, icon && img(icon, 36), h('div', null, h('strong', null, name), sub ? h('span', null, sub) : null)),
  ...rich(blocks),
]
