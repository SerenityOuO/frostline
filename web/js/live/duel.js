// 十個人的表：一條線是全場平均分，每個人是一個點。視窗夠寬才用，窄的時候改用 crowd.js 的頭像。
import { h, img } from '../core/dom.js'
import { go } from '../core/router.js'
import { flip, roll } from '../core/motion.js'
import { champTier } from '../ui/controls.js'
import { tooltip } from '../ui/tooltip.js'
import { trialTag } from '../ui/rated.js'
import { pct } from '../core/format.js'
import { about, mark } from './crowd.js'
import { better } from './picks.js'

const SPAN = 400 // 線的左右各代表幾分

export function duel(champions) {
  const board = h('div', { class: 'duel' }), people = new Map(), title = h('h2'), trial = trialTag()
  const el = h('section', { class: 'duel-box', hidden: true }, h('header', null, title, trial), board)

  function person(p) {
    let n = people.get(p.key)
    if (n) return n
    n = { face: h('span', { class: 'duel-face' }), swap: better(champions), name: h('span', { class: 'duel-name' }), score: h('b', { class: 'num' }), strip: h('span', { class: 'strip', 'aria-hidden': 'true' }), party: h('span', { class: 'party' }) }
    n.plot = h('div', { class: 'dev' }, h('i', { class: 'ci' }), h('i', { class: 'stem' }), h('i', { class: 'pt' }, h('b')))
    n.el = h('button', { type: 'button', class: 'duel-row', onClick: () => { if (n.p.record) go(`/rating/${encodeURIComponent(n.p.key)}`) } }, n.party, h('span', { class: 'duel-who' }, n.face, n.swap), n.name, n.plot, h('span', { class: 'duel-score' }, n.score), n.strip)
    for (const spot of [n.face, n.plot]) tooltip(spot, () => about(champions, n.p))
    people.set(p.key, n)
    return n
  }
  function paint(p, average) {
    const n = person(p), r = p.rating, info = champions[p.championId]
    n.p = p
    if (n.champ !== p.championId) { n.champ = p.championId; n.face.replaceChildren(info ? img(info.icon, 38, info.name) : h('span', { class: 'ico missing' }, '？')) }
    n.name.replaceChildren(h('span', null, p.hidden ? '已隱藏的玩家' : p.name || '玩家'), h('small', null, info && h('span', null, info.name),
      p.champion?.tier ? champTier(p.champion.tier) : null, p.champion?.winRate == null ? null : h('b', { class: 'num' }, `${pct(p.champion.winRate)}%`)))
    n.swap.update(p.swap)
    n.el.classList.toggle('me', !!p.me)
    n.el.setAttribute('aria-disabled', !p.record)
    n.party.dataset.p = p.party || ''
    n.party.title = p.party ? `第 ${p.party} 組，一起排的` : ''
    n.plot.classList.toggle('none', !r)
    if (r && average != null) {
      const d = r.score - average
      n.plot.style.setProperty('--v', Math.max(-1, Math.min(1, d / SPAN)).toFixed(3))
      n.plot.style.setProperty('--e', Math.min(1, r.error / SPAN).toFixed(3))
      n.plot.className = `dev ${d >= 0 ? 'up' : 'down'}${r.error > Math.abs(d) ? ' weak' : ''}`
    }
    if (r) roll(n.score, r.score, v => String(Math.round(v))); else { delete n.score.dataset.v; n.score.textContent = mark(p) }
    n.score.classList.toggle('none', !r && !p.record?.recent.length)
    n.strip.replaceChildren(...(p.record?.recent ?? []).slice(-20).map(w => h('i', { class: w ? 'w' : 'l' })))
    return n.el
  }
  const team = (t, average) => h('section', { class: `duel-team ${t.side || ''}`, 'aria-label': t.mine ? '我方' : '對面' },
    h('header', null, h('i', { class: 'side' }), h('h2', null, t.mine ? '我方' : '對面'), h('span', { class: 'grow' }), t.rating ? h('span', { class: 'num' }, `平均 ${Math.round(t.rating.score)}`) : null),
    t.players.map(p => paint(p, average)))

  el.update = (teams, trust) => {
    el.hidden = !teams.length
    if (!teams.length) return
    const scores = teams.flatMap(t => t.players).filter(p => p.rating).map(p => p.rating.score)
    const average = scores.length ? scores.reduce((a, b) => a + b, 0) / scores.length : null
    title.textContent = trust === 'failed' ? '最近勝率' : '隱藏分'
    trial.hidden = trust !== 'trial'
    board.classList.toggle('no-line', trust === 'failed')
    flip(board, () => board.replaceChildren(...teams.map(t => team(t, average))))
  }
  return el
}
