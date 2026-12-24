import { h } from '../core/dom.js'
import { stats, res } from '../core/data.js'
import { rankTable } from '../ui/ranktable.js'
import { segmented, field, slotOptions, roleOptions } from '../ui/controls.js'
import { itemName, col } from '../ui/things.js'

// 遊戲自己的分類很碎，合成玩家實際會問的幾種
const KINDS = [
  ['', '全部', null], ['ad', '物攻', ['Damage']], ['ap', '魔攻', ['SpellDamage']], ['crit', '暴擊', ['CriticalStrike']], ['as', '攻速', ['AttackSpeed']],
  ['hp', '生命', ['Health']], ['ar', '物防', ['Armor']], ['mr', '魔防', ['SpellBlock', 'MagicResist']], ['haste', '技能加速', ['AbilityHaste', 'CooldownReduction']], ['boots', '鞋子', ['Boots']],
]
export default async function items() {
  const [ranks, info, roles] = await Promise.all([stats('item-rankings'), res('items'), res('roles')])
  let role = '', slot = 'all', kind = '', query = ''
  const table = rankTable({
    label: '裝備', keyOf: r => r.id, baseline: { value: .5, label: '五成' }, sortKey: null, limit: 50, pair: true,
    name: r => itemName(info, r.id, { t: r.tier }), columns: [{ ...col.win, class: 'strong' }, col.pick],
    empty: '沒有符合條件的裝備。放寬其中一個條件再試。',
  })
  const draw = first => {
    const src = role ? ranks.roles[role] : ranks, want = KINDS.find(k => k[0] === kind)[2]
    table.update((slot === 'all' ? src.all : src.slots[slot]).filter(r => { const it = info[r.id]; return it && (!want || it.categories.some(c => want.includes(c))) && (!query || it.name.includes(query)) }), { keepDomain: !first })
  }
  draw(true)
  const el = h('div', { class: 'page' },
    h('h1', null, '裝備'),

    h('div', { class: 'bar top' },
      segmented({ label: '職業', value: '', options: roleOptions(roles), onChange: v => { role = v; draw() } }),
      h('span', { class: 'grow' }), field({ label: '找裝備', placeholder: '找裝備', onInput: v => { query = v; draw() } })),
    h('div', { class: 'bar' }, segmented({ label: '第幾件', value: 'all', options: slotOptions(), onChange: v => { slot = v; draw() } })),
    h('div', { class: 'bar' }, segmented({ label: '分類', value: '', options: KINDS.map(([value, label]) => ({ value, label })), onChange: v => { kind = v; draw() } })),
    table)
  return { el }
}
