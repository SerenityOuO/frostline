import { h, img } from '../core/dom.js'
import { avg, extra, res, whenNewer } from '../core/data.js'
import { link } from '../core/router.js'
import { pct, delta } from '../core/format.js'
import { swarm } from '../ui/swarm.js'
import { segmented, champTier, pageHead, roleOptions } from '../ui/controls.js'
import { tooltip } from '../ui/tooltip.js'
import { twCredit } from '../ui/things.js'
import { china, has, taiwan, withKit } from '../ui/sites.js'

// 同一張圖的三種看法。台服場數少很多，各看各的場數夠不夠
const VIEWS = [
  { value: 'avg', label: '平均', rate: r => r.winRate, games: r => r.samples },
  { value: 'cn', label: '國服', rate: r => china(r), games: r => r.samples },
  { value: 'tw', label: '台服', rate: r => taiwan(r), games: r => r.sites.arammeta?.games ?? 0 }]

export default async function home() {
  const [mixed, mixedAugs, kit, champions, roles, augments] = await Promise.all([
    avg('champions'), avg('augments'), extra('champion-rankings'), res('champions'), res('roles'), res('augments')])
  const rows = withKit(mixed.champions, kit?.rows).filter(r => champions[r.id]), augs = mixedAugs.all.filter(a => augments[a.id])
  const local = has(rows, 'arammeta')
  let view = VIEWS[0]
  const values = rows.flatMap(r => VIEWS.map(v => v.rate(r))).filter(v => v != null)
  const domain = [Math.min(...values) - .008, Math.max(...values) + .008]

  const chart = swarm({
    items: rows.map(r => ({ id: r.id, v: r.winRate, icon: champions[r.id].icon, row: r, info: champions[r.id] })), domain,
    describe: it => `${it.info.name}，勝率 ${pct(it.v)}%`,
    setup: (a, it) => {
      link(a, `/champions/${it.id}`, a)
      tooltip(a, () => [
        h('div', { class: 'tip-head' }, h('div', null, h('strong', null, it.info.name), h('span', null, it.info.title)), it.row.tier ? champTier(it.row.tier) : null),
        h('p', { class: 'num' }, `勝率 ${pct(it.row.winRate)}%${kit ? `　選取率 ${pct(it.row.pickRate)}%` : ''}`), local ? h('p', { class: 'num' }, `國服 ${pct(china(it.row))}%　台服 ${pct(taiwan(it.row))}%`) : null].filter(Boolean))
    },
  })
  const role = segmented({
    label: '職業', value: '', options: roleOptions(roles),
    onChange: v => chart.filter(it => !v || it.info.roles.includes(v)),
  })
  const where = local ? segmented({ label: '哪裡的數字', value: 'avg', options: VIEWS, onChange: v => { view = VIEWS.find(x => x.value === v); chart.move(it => view.rate(it.row)); fill() } }) : null

  const row = (path, icon, name, rate) => {
    const pic = img(icon, 28)
    if (path.startsWith('/augments')) pic.className = 'on-dark' // 海克斯圖示是白色線條，淺色底看不到
    return link(h('a', { class: 'mini' }, pic, h('span', null, name), h('b', { class: 'num' }, pct(rate)), h('small', { class: `num ${rate >= .5 ? 'up' : 'down'}` }, delta(rate - .5))), path, pic)
  }
  const list = (title, more, kids) => h('section', { class: 'mini-list' }, h('h2', null, title), kids, link(h('a', { class: 'textlink' }, '看完整排行'), more))
  const strong = h('div', { class: 'mini-rows' }), strongAugs = h('div', { class: 'mini-rows' })
  // 只列場次夠多的，免得幾十場的冷門項目衝到第一
  const best = (all, info, path) => all.filter(r => view.games(r) >= 3000 && view.rate(r) != null).sort((a, b) => view.rate(b) - view.rate(a)).slice(0, 5).map(r => row(`${path}/${r.id}`, info[r.id].icon, info[r.id].name, view.rate(r)))
  const fill = () => {
    strong.replaceChildren(...best(rows, champions, '/champions'))
    strongAugs.replaceChildren(...best(augs, augments, '/augments'))
  }
  fill()
  const quiet = rows.filter(r => r.pickRate < .04 && r.winRate > .5).sort((a, b) => b.winRate - a.winRate).slice(0, 5)

  const el = h('div', { class: 'page home' },
    pageHead('誰站在線的右邊', local && twCredit(), h('div', { class: 'home-tools' }, where, role)),
    chart,
    h('div', { class: 'mini-lists' },
      list('最強英雄', '/champions', strong),
      list('最強海克斯', '/augments', strongAugs),
      kit && list('少人玩但很強', '/oddities', quiet.map(r => row(`/champions/${r.id}`, champions[r.id].icon, champions[r.id].name, r.winRate)))))
  whenNewer(el, mixed, mixedAugs)
  return { el, title: '總覽', dispose: () => chart.dispose() }
}
