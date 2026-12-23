// 選角時的四位隊友：英雄、T 級、勝率。指著他才出現換成誰更搭。不放名字和戰績。
import { h } from '../core/dom.js'
import { better, seat } from './picks.js'

export function mates(champions) {
  const row = h('div', { class: 'seats' }), el = h('section', { class: 'mates', id: 'mates', hidden: true }, h('header', null, h('h2', null, '隊友')), row)
  let drawn = ''
  el.update = team => {
    const others = (team ?? []).filter(p => !p.me), now = JSON.stringify(others.map(p => [p.championId, p.champion, p.swap]))
    el.hidden = !others.length
    if (now === drawn) return
    drawn = now
    row.replaceChildren(...others.map(p => {
      const c = p.champion, to = champions[p.swap?.id], n = seat(champions, null, { id: p.championId, name: c?.name, tier: c?.tier, winRate: c?.winRate }, false), swap = better(champions)
      swap.update(p.swap)
      n.append(swap)
      n.tip = to ? [`換${to.name}更搭`, p.swap.tier, p.swap.winRate] : c?.fits ? ['最配隊友，不用換'] : null
      if (n.tip) n.setAttribute('aria-label', `${n.getAttribute('aria-label')}，${n.tip[0]}`)
      return n
    }))
  }
  return el
}
