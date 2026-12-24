import { h } from '../core/dom.js'
import { avg, extra, res, whenNewer } from '../core/data.js'
import { rankTable } from '../ui/ranktable.js'
import { segmented, field, pageHead, roleOptions } from '../ui/controls.js'
import { champName, col, twCredit } from '../ui/things.js'
import { has, siteCols, withKit } from '../ui/sites.js'

export default async function champions() {
  const [mixed, kit, info, roles] = await Promise.all([avg('champions'), extra('champion-rankings'), res('champions'), res('roles')])
  const rows = withKit(mixed.champions, kit?.rows).filter(r => info[r.id])
  let role = '', query = ''
  const table = rankTable({
    label: '英雄', keyOf: r => r.id, baseline: { value: .5, label: '五成' }, sortKey: null, limit: 50, pair: true,
    name: r => champName(info, r.id, { t: r.tier }), columns: [{ ...col.win, class: 'strong' }, ...siteCols(rows), ...(kit ? [col.pick, col.blue, col.red] : [])],
    empty: '沒有這位英雄。可以試試稱號或換個職業。',
  })
  const draw = first => {
    const q = query.toLowerCase()
    table.update(rows.filter(r => { const c = info[r.id]; return (!role || c.roles.includes(role)) && (!q || c.name.includes(q) || c.title.includes(q) || c.riotId.toLowerCase().includes(q)) }), { keepDomain: !first })
  }
  draw(true)
  const el = h('div', { class: 'page' },
    pageHead('英雄', has(rows, 'arammeta') && twCredit()),
    h('div', { class: 'bar top' },
      segmented({ label: '職業', value: '', options: roleOptions(roles), onChange: v => { role = v; draw() } }),
      h('span', { class: 'grow' }), field({ label: '找英雄', placeholder: '找英雄', onInput: v => { query = v; draw() } })),
    table)
  whenNewer(el, mixed)
  return { el }
}
