import { h, append } from '../core/dom.js'
import { state } from '../core/data.js'

let uid = 0
// 分段切換：底下的滑塊滑到選中的項目
export function segmented({ label, options, value, onChange, compact = false }) {
  const name = `seg${++uid}`
  const thumb = h('span', { class: 'seg-thumb', 'aria-hidden': 'true' })
  const root = h('div', { class: 'seg' + (compact ? ' compact' : ''), role: 'radiogroup', 'aria-label': label }, thumb)
  for (const o of options) {
    const input = h('input', { type: 'radio', name, id: `${name}-${o.value || 'all'}`, value: String(o.value), checked: o.value === value })
    input.addEventListener('change', () => { place(); onChange(o.value) })
    root.append(input, h('label', { for: input.id, class: o.class || null }, o.dot ? h('i', { class: `dot ${o.dot}` }) : null, o.label))
  }
  function place(instant) {
    const on = root.querySelector('input:checked + label')
    thumb.hidden = !on
    if (!on) return
    if (instant) thumb.style.transition = 'none'
    Object.assign(thumb.style, { width: `${on.offsetWidth}px`, height: `${on.offsetHeight}px`, transform: `translate(${on.offsetLeft}px, ${on.offsetTop}px)` })
    if (instant) requestAnimationFrame(() => { thumb.style.transition = '' })
  }
  new ResizeObserver(() => place(true)).observe(root)
  // 沒有這一項就都不選
  root.set = v => { for (const i of root.querySelectorAll('input')) i.checked = i.value === String(v); place() }
  return root
}

export function field({ label, placeholder, onInput }) {
  const id = `f${++uid}`
  const input = h('input', { type: 'search', id, placeholder, autocomplete: 'off', spellcheck: 'false' })
  input.addEventListener('input', () => onInput(input.value.trim()))
  return h('div', { class: 'field' }, h('label', { for: id, class: 'sr' }, label), input)
}

export function toggle({ label, value, onChange }) {
  const input = h('input', { type: 'checkbox', role: 'switch', 'aria-label': label, checked: value, onChange: e => onChange(e.target.checked) })
  const root = h('span', { class: 'toggle' }, input, h('i'))
  root.set = v => { input.checked = v }
  return root
}

export const RARITY = { silver: '白銀', gold: '黃金', prismatic: '稜彩' }
const TIERS = ['S', 'A', 'B', 'C', 'D']
// 資料一律是 S～D，要顯示哪一種叫法看設定
const WORDS = { S: '夯', A: '頂級', B: '人上人', C: 'NPC', D: '拉完了' }
export const tierName = t => state.tierNames === 'letters' ? t : WORDS[t] ?? t
export const tier = t => h('span', { class: `tier t${t}${state.tierNames === 'letters' ? ' roman' : ''}`, title: `${t} 級，由高到低是 ${TIERS.map(tierName).join('、')}` }, tierName(t))
// 英雄固定寫 T0～T4，不跟著上面的叫法換。排行檔給的是 S～D，選角資料主程式已經換成 T0～T4，兩種都收
export const champTier = t => {
  const level = TIERS.includes(t) ? TIERS.indexOf(t) : Number(t[1])
  return h('span', { class: `tier roman t${TIERS[level]}`, title: '由強到弱是 T0 到 T4' }, `T${level}`)
}

export function note(text) { return h('p', { class: 'note' }, text) }
/** 頁首：標題在左，出處或切換在右，同一條線上 */
export const pageHead = (title, ...aside) => h('header', { class: 'page-head' }, h('h1', null, title), ...aside)
export function section(id, title, aside, ...kids) {
  return append(h('section', { class: 'block', id }), [h('header', { class: 'block-head' }, h('h2', null, title), aside), ...kids])
}

const nth = (n, unit) => Array.from({ length: n }, (_, i) => ({ value: String(i + 1), label: `第 ${i + 1} ${unit}` }))
export const rarityOptions = () => [{ value: '', label: '全部' }, ...Object.entries(RARITY).reverse().map(([k, v]) => ({ value: k, label: v, dot: k }))]
export const stageOptions = () => [{ value: 'all', label: '不分次' }, ...nth(4, '次')]
export const slotOptions = () => [{ value: 'all', label: '不分先後' }, ...nth(6, '件')]
export const roleOptions = roles => [{ value: '', label: '全部' }, ...Object.entries(roles).map(([k, r]) => ({ value: k, label: r.name }))]
