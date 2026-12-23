import { h } from '../core/dom.js'
import { stats, res } from '../core/data.js'
import { rankTable } from '../ui/ranktable.js'
import { segmented, section, tier, note, rarityOptions, slotOptions } from '../ui/controls.js'
import { champName, augName, col } from '../ui/things.js'
import { detailHead, fact } from '../ui/detail.js'
import { pct, share, int } from '../core/format.js'

export default async function item({ id }) {
  const [items, champions, augments] = await Promise.all([res('items'), res('champions'), res('augments')])
  const me = items[id]
  if (!me) throw new Error('這個版本沒有這件裝備')
  const sub = me.priceTotal ? `${int(me.priceTotal)} 金` : '無法直接購買'
  const d = await stats(`item-details/${id}`).catch(e => { if (e.status === 404) return null; throw e })
  if (!d) return { title: me.name, el: h('div', { class: 'page' }, detailHead({ icon: me.icon, name: me.name, sub, blocks: me.tooltip?.blocks }), note('這件裝備不列入成裝統計，或這個版本太少人買。')) }
  const s = d.item

  const bySlot = [1, 2, 3, 4, 5, 6].map(n => ({ n, ...(d.slots[n] || {}) })).filter(r => r.sampleCount)
  const slotTable = rankTable({
    label: '第幾件買', ranked: false, keyOf: r => r.n, baseline: { value: s.winRate, label: '平均' }, sortKey: null,
    name: r => ({ kids: h('span', { class: 'label' }, h('span', null, `第 ${r.n} 件`)) }), columns: [col.gain(() => s.winRate, '差多少'), col.win, col.pick],
  })
  slotTable.update(bySlot)

  let slot = 'all'
  const champTable = rankTable({
    label: '英雄', keyOf: r => r.championId, baseline: { label: '那位英雄平常的勝率' }, baseOf: r => r.championWinRate, sortKey: null, limit: 15,
    name: r => champName(champions, r.championId), columns: [col.gain(r => r.championWinRate), col.win, col.pick], empty: '很少人把它當成這個順位買。',
  })
  const drawChamps = () => champTable.update((slot === 'all' ? d.champions.all : d.champions.slots[slot]).filter(r => champions[r.championId]))
  drawChamps()

  let rarity = ''
  const augTable = d.augments.length ? rankTable({
    label: '海克斯', keyOf: r => r.augmentId, baseline: { label: '那個海克斯平常的勝率' }, baseOf: r => r.augmentWinRate, sortKey: null, limit: 12,
    name: r => augName(augments, r.augmentId), columns: [col.gain(r => r.augmentWinRate), col.win, col.pick],
  }) : null
  const drawAugs = () => augTable?.update(d.augments.filter(r => augments[r.augmentId] && (!rarity || augments[r.augmentId].rarity === rarity)))
  drawAugs()

  const el = h('div', { class: 'page thing' },
    detailHead({
      icon: me.icon, name: me.name, sub, blocks: me.tooltip?.blocks,
      main: h('div', { class: 'fact main' }, h('span', null, '勝率'), h('b', { class: 'num' }, pct(s.winRate)), tier(s.tier)),
      facts: [fact('選取率', share(s.pickRate))],
    }),
    section('slots', '第幾件買比較好', null, slotTable),
    section('champions', '誰買最賺', null,
      h('div', { class: 'bar' }, segmented({ label: '第幾件', value: 'all', options: slotOptions(), onChange: v => { slot = v; drawChamps() } })), champTable),
    augTable ? section('augments', '搭哪些海克斯', null,
      h('div', { class: 'bar' }, segmented({ label: '稀有度', value: '', options: rarityOptions(), onChange: v => { rarity = v; drawAugs() } })), augTable) : null)
  return { el, title: me.name }
}
