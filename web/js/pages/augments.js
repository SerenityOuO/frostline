import { h } from '../core/dom.js'
import { avg, extra, res, whenNewer } from '../core/data.js'
import { rankTable } from '../ui/ranktable.js'
import { segmented, field, pageHead, rarityOptions, stageOptions } from '../ui/controls.js'
import { augName, col, twCredit } from '../ui/things.js'
import { has, siteCols, withKit } from '../ui/sites.js'

export default async function augments() {
  const [mixed, kit, info] = await Promise.all([avg('augments'), extra('augment-rankings'), res('augments')])
  const lists = { all: withKit(mixed.all, kit?.all) }
  for (const n in mixed.stages) lists[n] = withKit(mixed.stages[n], kit?.stages[n])
  let rarity = '', stage = 'all', query = ''
  const table = rankTable({
    label: '海克斯', keyOf: r => r.id, baseline: { value: .5, label: '五成' }, sortKey: null, limit: 50, pair: true,
    name: r => augName(info, r.id, { t: r.tier }), columns: [{ ...col.win, class: 'strong' }, ...siteCols(lists.all), ...(kit ? [col.pick, col.blue, col.red] : [])],
    empty: '沒有符合條件的海克斯。換個稀有度或清掉文字再試。',
  })
  const draw = first => table.update(lists[stage].filter(r => info[r.id] && (!rarity || info[r.id].rarity === rarity) && (!query || info[r.id].name.includes(query))), { keepDomain: !first })
  draw(true)
  const el = h('div', { class: 'page' },
    pageHead('海克斯', has(lists.all, 'arammeta') && twCredit()),
    h('div', { class: 'bar top' },
      segmented({ label: '稀有度', value: '', options: rarityOptions(), onChange: v => { rarity = v; draw() } }),
      segmented({ label: '第幾次選', value: 'all', options: stageOptions(), onChange: v => { stage = v; draw() } }),
      h('span', { class: 'grow' }), field({ label: '找海克斯', placeholder: '找海克斯', onInput: v => { query = v; draw() } })),
    table)
  whenNewer(el, mixed)
  return { el }
}
