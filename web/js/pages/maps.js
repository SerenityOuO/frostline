import { h, img } from '../core/dom.js'
import { stats, res } from '../core/data.js'
import { rankTable } from '../ui/ranktable.js'
import { segmented, field, rarityOptions, stageOptions, roleOptions } from '../ui/controls.js'
import { champName, augName, col } from '../ui/things.js'
import { pct, clock } from '../core/format.js'

export default async function maps() {
  const [ranks, info, champions, augments, roles, usual] = await Promise.all([
    stats('map-rankings'), res('maps'), res('champions'), res('augments'), res('roles'), stats('champion-rankings')])
  const normal = new Map(usual.rows.map(r => [r.id, r.winRate]))
  let mapId = ranks.rows[0].id, what = 'champions', role = '', stage = 'all', rarity = '', query = '', ticket = 0

  const cards = h('div', { class: 'maps' }, ranks.rows.map(m => h('button', { type: 'button', class: 'map', 'aria-pressed': String(m.id === mapId), data: { id: m.id }, onClick: () => { mapId = m.id; draw() } },
    img(info[m.id].icon, 320),
    h('strong', null, info[m.id].name),
    h('span', { class: 'num' }, `${pct(m.occurrenceRate)}% 的對局　平均 ${clock(m.averageGameDuration)}`),
    h('div', { class: 'sides' }, h('b', { class: 'num' }, pct(m.blueWinRate)),
      h('i', { 'aria-hidden': 'true' }, h('i', { style: { flex: String(m.blueWinRate) }, class: 'blue' }), h('i', { style: { flex: String(m.redWinRate) }, class: 'red' })),
      h('b', { class: 'num' }, pct(m.redWinRate))),
    h('span', { class: 'sides-label' }, h('span', null, '藍方勝率'), h('span', null, '紅方勝率')))))

  const champTable = rankTable({
    label: '英雄', keyOf: r => r.id, baseline: { value: .5, label: '五成' }, sortKey: null, limit: 20, pair: true, name: r => champName(champions, r.id, { t: r.tier }),
    columns: [{ ...col.win, class: 'strong' }, col.gain(r => normal.get(r.id) ?? r.winRate, '比平常'), col.pick, col.blue, col.red], empty: '沒有這位英雄。',
  })
  const augTable = rankTable({
    label: '海克斯', keyOf: r => r.id, baseline: { value: .5, label: '五成' }, sortKey: null, limit: 20, pair: true, name: r => augName(augments, r.id, { t: r.tier }),
    columns: [{ ...col.win, class: 'strong' }, col.pick, col.blue, col.red], empty: '沒有符合條件的海克斯。',
  })
  const roleSeg = segmented({ label: '職業', value: '', options: roleOptions(roles), onChange: v => { role = v; draw() } })
  const raritySeg = segmented({ label: '稀有度', value: '', options: rarityOptions(), onChange: v => { rarity = v; draw() } })
  const stageSeg = segmented({ label: '第幾次選', value: 'all', options: stageOptions(), onChange: v => { stage = v; draw() } })
  const title = h('h2')

  async function draw() {
    const mine = ++ticket
    for (const c of cards.children) c.setAttribute('aria-pressed', String(Number(c.dataset.id) === mapId))
    const d = await stats(`map-details/${mapId}`)
    if (mine !== ticket) return
    const champs = what === 'champions'
    title.textContent = `在${info[mapId].name}`
    champTable.hidden = roleSeg.hidden = !champs
    augTable.hidden = raritySeg.hidden = stageSeg.hidden = champs
    if (champs) champTable.update(d.champions.filter(r => champions[r.id] && (!role || champions[r.id].roles.includes(role)) && (!query || champions[r.id].name.includes(query))))
    else augTable.update((stage === 'all' ? d.augments.all : d.augments.stages[stage]).filter(r => augments[r.id] && (!rarity || augments[r.id].rarity === rarity) && (!query || augments[r.id].name.includes(query))))
  }
  await draw()
  const el = h('div', { class: 'page' },
    h('h1', null, '地圖'), cards,
    h('section', { class: 'block' }, h('header', { class: 'block-head' }, title),
      h('div', { class: 'bar' },
        segmented({ label: '看什麼', value: 'champions', options: [{ value: 'champions', label: '英雄' }, { value: 'augments', label: '海克斯' }], onChange: v => { what = v; draw() } }),
        roleSeg, raritySeg, stageSeg, h('span', { class: 'grow' }), field({ label: '篩選', placeholder: '找名稱', onInput: v => { query = v; draw() } })),
      champTable, augTable))
  return { el }
}
