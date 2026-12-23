// 每個人的隱藏分：線是平均，頭像浮得越高分數越高。選角時只有自己這隊，頭像上面標英雄的 T 級；載入之後十個人同一條線。
import { h, img } from '../core/dom.js'
import { go } from '../core/router.js'
import { glide, roll } from '../core/motion.js'
import { tooltip } from '../ui/tooltip.js'
import { noScoreWhy, strip, trialTag } from '../ui/rated.js'
import { pct } from '../core/format.js'
import { better } from './picks.js'

const LEAST = 150   // 線的上下至少各代表幾分；大家差不多強時，不要把小差距畫得很誇張

// 沒有分數的人給最近勝率，連戰績都沒有就只留符號。原因不寫在畫面上，指著頭像才看得到
export function mark(p) {
  const won = p.record?.recent
  return p.ratingState === 'loading' ? '…' : won?.length ? `${pct(won.reduce((a, w) => a + w, 0) / won.length, 0)}%` : '—'
}
export function about(champions, { rating: r, record: c, name, hidden, championId, ...p }) {
  const why = !r && noScoreWhy(p)
  return [h('strong', null, hidden ? '已隱藏的玩家' : name || '玩家'), champions[championId] && h('p', { class: 'num' }, champions[championId].name, p.champion?.tier && `　${p.champion.tier}`, p.champion?.winRate != null && `　${pct(p.champion.winRate)}%`),
    champions[p.swap?.id] ? h('p', { class: 'num' }, `換${champions[p.swap.id].name}更搭`, p.swap.tier && `　${p.swap.tier}`, p.swap.winRate != null && `　${pct(p.swap.winRate)}%`) : !p.me && p.champion?.fits && h('p', null, '最配隊友，不用換'),
    r ? h('p', { class: 'num' }, `${Math.round(r.score)} ±${Math.round(r.error)}，用 ${c?.games ?? 0} 場算的`) : why && h('p', null, `${why}。`),
    c?.recent.length ? h('p', null, `最近 ${c.recent.length} 場`, strip(c.recent)) : null,
    c?.championGames ? h('p', { class: 'num' }, `這隻 ${c.championGames} 場，贏 ${pct(c.championWinRate, 0)}%`) : null].filter(Boolean)
}

export function crowd(champions) {
  const field = h('div', { class: 'crowd-field' }), title = h('h2'), trial = trialTag(), nodes = new Map()
  const line = h('i', { class: 'crowd-line' }), people = h('div', { class: 'crowd-row' })
  field.append(line, people)
  const el = h('section', { class: 'crowd', id: 'crowd', hidden: true }, h('header', null, title, trial), field)

  function person(p) {
    let n = nodes.get(p.key)
    if (n) return n
    n = { tier: h('b'), face: h('span', { class: 'who-face' }), swap: better(champions), score: h('b', { class: 'num' }), name: h('small', { class: 'who-name' }) }
    n.el = h('button', { type: 'button', class: 'who-is', onClick: () => { if (n.p.record) go(`/rating/${encodeURIComponent(n.p.key)}`) } }, h('i', { class: 'who-error' }), h('span', { class: 'who-float' }, n.tier, n.face, n.score, n.swap), n.name)
    tooltip(n.el, () => about(champions, n.p))
    nodes.set(p.key, n)
    return n
  }
  function paint(p, middle, span) {
    const n = person(p), r = p.rating, words = r ? '' : mark(p), level = p.champion?.tier
    n.p = p
    if (n.champion !== p.championId) { n.champion = p.championId; n.face.replaceChildren(champions[p.championId] ? img(champions[p.championId].icon, 40, champions[p.championId].name) : h('span', { class: 'ico missing' }, '？')) }
    n.swap.update(p.swap)
    n.el.className = `who-is${p.me ? ' me' : ''}${r || words.endsWith('%') ? '' : ' none'}`
    n.el.setAttribute('aria-disabled', !p.record)
    n.el.dataset.p = p.party || ''
    n.el.style.setProperty('--y', r ? ((r.score - middle) / span).toFixed(3) : 0)
    n.el.style.setProperty('--e', r ? Math.min(1, r.error / span).toFixed(3) : 0)
    if (r) roll(n.score, r.score, v => String(Math.round(v))); else { delete n.score.dataset.v; n.score.textContent = words }
    n.tier.className = `seat-tier${level ? ` m${level[1]}` : ''}`
    n.tier.textContent = level ?? ''
    n.name.textContent = p.hidden ? '已隱藏' : p.name || '玩家'
    n.el.setAttribute('aria-label', `${p.hidden ? '已隱藏的玩家' : p.name || '玩家'}，${level ? `${level}，` : ''}${champions[p.swap?.id] ? `換${champions[p.swap.id].name}更搭，` : ''}${r ? `${Math.round(r.score)} 分` : words.endsWith('%') ? `最近勝率 ${words}` : noScoreWhy(p) ?? '計算中'}`)
    return n.el
  }

  el.update = (teams, trust) => {
    el.hidden = !teams.length
    if (!teams.length) return
    const scores = teams.flatMap(t => t.players).filter(p => p.rating).map(p => p.rating.score)
    const middle = scores.length ? scores.reduce((a, b) => a + b, 0) / scores.length : 0
    const span = Math.max(LEAST, ...scores.map(s => Math.abs(s - middle))), both = teams.length > 1
    title.textContent = `${both ? '兩隊' : '隊友'}的${trust === 'failed' ? '最近勝率' : '隱藏分'}`
    trial.hidden = trust !== 'trial'
    el.classList.toggle('both', both)
    el.classList.toggle('flat', !scores.length)
    glide(people, () => people.replaceChildren(...teams.flatMap((t, i) => [i ? h('i', { class: 'crowd-gap' }) : null, ...t.players.map(p => paint(p, middle, span))]).filter(Boolean)))
  }
  return el
}
