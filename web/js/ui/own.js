// 戰績、生涯、成就是同一頁的三個分頁，英雄分析從前兩頁點進去。四頁共用的都在這裡：標題、頭像、評級、圖、換頁時誰飛去哪裡。
import { h, img } from '../core/dom.js'
import { api, warm } from '../core/data.js'
import { hear } from '../core/host.js'
import { go, refresh } from '../core/router.js'
import { tier } from './controls.js'
import { gradeOf } from './stand.js'
import { tooltip } from './tooltip.js'

const PAGES = [['/games', '戰績'], ['/career', '生涯'], ['/feats', '成就']]

/** 三個大標題，亮的是現在這一頁，底下那條線滑過去。三頁是平的，換來換去，返回一次就離開 */
export const tabs = (now, ...aside) => h('header', { class: 'page-head kin' }, h('nav', { 'aria-label': '戰績的分頁' }, PAGES.map(([path, label]) => path === now
  ? h('h1', { class: 'kin-tab', 'aria-current': 'page' }, label, h('i', { class: 'kin-line', 'aria-hidden': 'true' }))
  : h('a', { class: 'kin-tab', href: `#${path}`, onPointerenter: () => warm('norms'), onClick: e => { e.preventDefault(); go(path, { instead: true }) } }, label))), ...aside)

/** 贏過幾 %：沒有人是 0，也沒有人是 100 */
export const beaten = p => Math.min(99, Math.max(1, Math.round(p * 100)))
/** 評級，和海克斯同一套叫法；滑鼠停著看得到贏過幾 % */
export const grade = p => tooltip(Object.assign(tier(gradeOf(p)), { title: '' }), () => h('p', { class: 'num' }, `贏過 ${beaten(p)}%`))
export const roleMark = (roles, role) => h('i', { class: 'role-mark', style: { '--m': `url(/api/img/${roles[role].icon})` }, 'aria-hidden': 'true' })
/** 畫線條用的 */
export function vector(tag, props = {}, ...kids) {
  const el = document.createElementNS('http://www.w3.org/2000/svg', tag)
  for (const [k, v] of Object.entries(props)) el.setAttribute(k, v)
  el.append(...kids)
  return el
}

/** 英雄的方形頭像。按下去長成他那一頁的大圖；換分頁時兩頁都有的，自己飛過去 */
export const badge = (champions, id, size) => h('span', { class: 'ico', data: { h: id, shared: 'art' } }, img(champions[id].icon, size, champions[id].name))
let left = 0
/** 英雄分析收掉的那一刻說一聲，接著換上來的那一頁才知道大圖要縮回哪一個頭像 */
export const leaving = id => { left = id; setTimeout(() => { left = 0 }) }
const inside = r => r.width && r.bottom > 0 && r.top < innerHeight
/** 從英雄分析回來，大圖縮回哪一個頭像。這一頁剛剛才看過，直接就在那裡，不再一個一個進場。去看某一場的不算回來 */
export function cameFrom(el) {
  const icon = history.state?.focus ? null : el.querySelector(`[data-h="${left}"]`)
  if (!icon || !inside(icon.getBoundingClientRect())) return null
  for (const a of el.getAnimations({ subtree: true })) if (!(a instanceof CSSAnimation)) a.finish()
  return icon
}
/** 正要從英雄分析換過來：數字不用再從 0 跳上去 */
export const afterPoster = () => !!document.querySelector('#outlet > .poster')

/** 開著的時候打完一場、補上成績，整頁換成新的。b：book() 給的。回傳的叫一次就不再聽 */
export const follow = b => hear('games', () => api('games').then(({ games }) => { if (JSON.stringify(games) !== b.text) refresh() }, () => {}))

/** 換分頁時一起動的：標題底下那條線、兩頁都看得到的英雄、贏幾成的那個大數字。was 是還在畫面上的那一頁，icons 是新的這一頁一開始就看得到的頭像 */
export function tie(was, el, icons) {
  const pair = (from, to, name) => { if (from && to && inside(from.getBoundingClientRect())) for (const e of [from, to]) e.style.viewTransitionName = name }
  for (const icon of icons) pair(was.querySelector(`[data-h="${icon.dataset.h}"]`), icon, `hero-${icon.dataset.h}`)
  for (const name of ['kin-line', 'won-part']) pair(was.querySelector(`.${name}`), el.querySelector(`.${name}`), name)
}
/** 飛完要放掉，不然下一次換頁會認錯 */
export async function untie(el, moved) {
  await moved?.rest(900)
  for (const e of el.querySelectorAll('.ico[data-h], .won-part, .kin-line')) e.style.viewTransitionName = ''
}
