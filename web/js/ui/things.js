// 英雄、海克斯、裝備在表格與清單裡的固定長相，各頁共用。
import { h, img } from '../core/dom.js'
import { link } from '../core/router.js'
import { pct, share, delta } from '../core/format.js'
import { RARITY, tier, champTier } from './controls.js'
import { openOutside } from '../core/host.js'
import { tooltip, describe } from './tooltip.js'

const label = (name, sub) => h('span', { class: 'label' }, h('span', null, name), sub ? h('small', null, sub) : null)

// 給 rankTable 的 name 用
export const champName = (champions, id, { sub, t } = {}) => {
  const c = champions[id], pic = img(c.icon, 34)
  return { tag: 'a', kids: [h('span', { class: 'ico' }, pic), label(c.name, sub), t ? champTier(t) : null], setup: el => link(el, `/champions/${id}`, pic) }
}
export const augName = (augments, id, { sub, t } = {}) => {
  const a = augments[id], pic = img(a.icon, 34)
  return { tag: 'a', kids: [h('span', { class: `aug ${a.rarity}` }, pic), label(a.name, sub), t ? tier(t) : null],
    setup: el => { link(el, `/augments/${id}`, pic); tooltip(el.querySelector('.rt-name'), describe(a.icon, a.name, `${RARITY[a.rarity]}海克斯`, a.tooltip?.blocks)) } }
}
export const itemName = (items, id, { t } = {}) => {
  const it = items[id], pic = img(it.icon, 34)
  return { tag: 'a', kids: [h('span', { class: 'ico' }, pic), label(it.name), t ? tier(t) : null],
    setup: el => { link(el, `/items/${id}`, pic); tooltip(el.querySelector('.rt-name'), describe(it.icon, it.name, null, it.tooltip?.blocks)) } }
}

// 單獨的小圖示
export const champIcon = (champions, id, size) => {
  const c = champions[id], pic = img(c.icon, size)
  return link(tooltip(h('a', { class: 'ico', 'aria-label': c.name }, pic), () => [h('strong', null, c.name), h('p', null, c.title)]), `/champions/${id}`, pic)
}
export const augIcon = (augments, id, size) => {
  const a = augments[id], pic = img(a.icon, size)
  return link(tooltip(h('a', { class: `aug ${a.rarity}`, 'aria-label': a.name }, pic), describe(a.icon, a.name, `${RARITY[a.rarity]}海克斯`, a.tooltip?.blocks)), `/augments/${id}`, pic)
}
// 只有圖，不能點；放在本來就能點的一列裡用
export const augFace = (augments, id, size) => {
  const a = augments[id]
  return tooltip(h('span', { class: `aug ${a.rarity}` }, img(a.icon, size)), describe(a.icon, a.name, `${RARITY[a.rarity]}海克斯`, a.tooltip?.blocks))
}
// 用過一次會換成另一個號碼的裝備，來源的名單裡只有還沒用的那件
const SPENT = { 2421: 2420 }
export const itemFace = (items, id, size) => {
  const it = items[id] ?? items[SPENT[id]]
  return it ? tooltip(h('span', { class: 'ico' }, img(it.icon, size)), describe(it.icon, it.name, it.priceTotal ? `${it.priceTotal} 金` : null, it.tooltip?.blocks)) : h('span', { class: 'ico missing' }, '？')
}
const spellIcon = (spells, id, size) => tooltip(h('span', { class: 'ico', tabindex: '0' }, img(spells[id].icon, size, spells[id].name)), describe(spells[id].icon, spells[id].name, null, spells[id].tooltip?.blocks))
export const spellPair = (spells, list, size) => h('span', { class: 'order' }, list.map(x => spellIcon(spells, x.id, size)))
// 「E>Q>W」：先點滿哪一個。skills 是這位英雄自己的四個技能
export const skillOrder = (skills, order, size) => h('span', { class: 'order' }, order.split('>').flatMap((k, i) => [i ? h('i', { class: 'then' }) : null,
  tooltip(h('span', { class: 'ico skill', tabindex: '0', data: { k } }, img(skills[k].icon, size, skills[k].name)), describe(skills[k].icon, skills[k].name, k, skills[k].tooltip?.blocks))]))
export const itemIcon = (items, id, size) => {
  const it = items[id]
  if (!it) return h('span', { class: 'ico missing' }, '？')
  const pic = img(it.icon, size)
  return link(tooltip(h('a', { class: 'ico', 'aria-label': it.name }, pic), describe(it.icon, it.name, it.priceTotal ? `${it.priceTotal} 金` : null, it.tooltip?.blocks)), `/items/${id}`, pic)
}

export const col = {
  win: { key: 'win', label: '勝率', value: r => r.winRate, format: v => pct(v) },
  pick: { key: 'pick', label: '選取率', value: r => r.pickRate, format: share },
  blue: { key: 'blue', label: '藍方', value: r => r.blueWinRate, format: v => pct(v), wide: true },
  red: { key: 'red', label: '紅方', value: r => r.redWinRate, format: v => pct(v), wide: true },
  gain: (of, text = '賺多少') => ({ key: 'gain', label: text, value: r => r.winRate - of(r), format: v => delta(v), class: 'strong', width: '76px' }),
}

// AramMeta 的條款：有它數字的每一頁，都要有點得到的來源標示。放在頁面最下面：放在標題旁邊會像是可以切的東西
export const twCredit = path => {
  const url = `https://arammeta.com/${path || ''}?ref=frostline`
  return h('a', { class: 'credit', href: url, target: '_blank', rel: 'noopener', onClick: e => openOutside(e, url) }, 'Data: AramMeta')
}
export const twFoot = path => h('footer', { class: 'page-foot' }, twCredit(path))

// 來源的排名會把少數人用、剛好贏很多的排在前面。
// 推薦一律用「至少一成的人這樣選，其中勝率最高」；都不到一成就挑最多人用的。
export function reliable(list, floor = .1) {
  const common = (list || []).filter(x => x.pickRate >= floor)
  return common.length ? common.reduce((a, b) => (b.winRate > a.winRate ? b : a)) : [...(list || [])].sort((a, b) => b.pickRate - a.pickRate)[0]
}

export const combos = (list, augments, base) => h('div', { class: 'combos' }, list.filter(c => c.augmentIds.every(i => augments[i])).map(c => h('div', { class: 'combo' },
  c.augmentIds.map(i => augIcon(augments, i, 34)),
  h('span', null, c.augmentIds.map(i => augments[i].name).join('、')),
  h('b', { class: 'num' }, pct(c.winRate)), h('small', { class: `num ${c.winRate >= base ? 'up' : 'down'}` }, delta(c.winRate - base)))))
