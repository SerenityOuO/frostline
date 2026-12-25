import { h } from '../core/dom.js'
import { avg, stats, res } from '../core/data.js'
import { rankTable } from '../ui/ranktable.js'
import { segmented, section, tier, note, stageOptions, slotOptions, RARITY } from '../ui/controls.js'
import { champName, itemName, col, combos, twFoot } from '../ui/things.js'
import { detailHead, fact } from '../ui/detail.js'
import { pct, share } from '../core/format.js'
import { china } from '../ui/sites.js'

export default async function augment({ id }) {
  const [augments, champions, items] = await Promise.all([res('augments'), res('champions'), res('items')])
  const me = augments[id]
  if (!me) throw new Error('這個版本沒有這個海克斯')
  const d = await stats(`augment-details/${id}`).catch(e => { if (e.status === 404) return null; throw e })
  if (!d) return { title: me.name, el: h('div', { class: 'page' }, detailHead({ icon: me.icon, frame: me.rarity, name: me.name, sub: `${RARITY[me.rarity]}海克斯`, blocks: me.tooltip?.blocks }), note('這個版本太少人拿到它，還沒有統計。')) }
  const s = d.augment, mine = (await avg('augments')).all.find(r => r.id === s.id) ?? { ...s, sites: {} }, { arammeta } = mine.sites

  const byStage = [1, 2, 3, 4].map(n => ({ n, ...(d.stages[n]?.[0] || {}) })).filter(r => r.sampleCount)
  const stageTable = byStage.length > 1 ? rankTable({
    label: '第幾次選到', ranked: false, keyOf: r => r.n, baseline: { value: s.winRate, label: '平均' }, sortKey: null,
    name: r => ({ kids: h('span', { class: 'label' }, h('span', null, `第 ${r.n} 次`)) }), columns: [col.gain(() => s.winRate, '差多少'), col.win, col.pick],
  }) : null
  stageTable?.update(byStage)

  let stage = 'all'
  const champTable = rankTable({
    label: '英雄', keyOf: r => r.championId, baseline: { label: '那位英雄平常的勝率' }, baseOf: r => r.championWinRate, sortKey: null, limit: 15,
    name: r => champName(champions, r.championId), columns: [col.gain(r => r.championWinRate), col.win, col.pick],
    empty: '這一次很少人在這裡拿到它。',
  })
  const drawChamps = () => champTable.update((stage === 'all' ? d.champions.all : d.champions.stages[stage]).filter(r => champions[r.championId]))
  drawChamps()

  let slot = 'all'
  const itemTable = d.items.all.length ? rankTable({
    label: '裝備', keyOf: r => r.id, baseline: { label: '那件裝備平常的勝率' }, baseOf: r => r.itemWinRate, sortKey: null, limit: 10,
    name: r => itemName(items, r.id), columns: [col.gain(r => r.itemWinRate), col.win, col.pick],
  }) : null
  const drawItems = () => itemTable?.update((slot === 'all' ? d.items.all : d.items.slots[slot]).filter(r => items[r.id]))
  drawItems()

  const el = h('div', { class: 'page thing' },
    detailHead({
      icon: me.icon, frame: me.rarity, name: me.name, sub: `${RARITY[me.rarity]}海克斯`, blocks: me.tooltip?.blocks,
      main: h('div', { class: 'fact main' }, h('span', null, '勝率'), h('b', { class: 'num' }, pct(mine.winRate)), mine.tier ? tier(mine.tier) : null),
      facts: [arammeta ? [fact('國服', pct(china(mine))), fact('台服', pct(arammeta.winRate))] : null, fact('選取率', share(s.pickRate)), fact('藍方', pct(s.blueWinRate)), fact('紅方', pct(s.redWinRate))],
    }),
    stageTable ? section('stages', '第幾次拿比較好', null, stageTable) : null,
    section('champions', '誰拿最賺', null,
      byStage.length > 1 ? h('div', { class: 'bar' }, segmented({ label: '第幾次選', value: 'all', options: stageOptions(), onChange: v => { stage = v; drawChamps() } })) : null, champTable),
    d.combinations.length ? section('combos', '湊在一起更強', null, combos(d.combinations.slice(0, 10), augments, s.winRate)) : null,
    itemTable ? section('items', '配什麼裝備', null,
      h('div', { class: 'bar' }, segmented({ label: '第幾件', value: 'all', options: slotOptions(), onChange: v => { slot = v; drawItems() } })), itemTable) : null, arammeta && twFoot())
  return { el, title: me.name }
}
