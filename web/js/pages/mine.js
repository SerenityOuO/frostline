// 自己的一位英雄：和大家玩這位英雄的時候比，站在哪裡。大圖上寫是哪一級，左邊的雷達圖看哪裡比大家好、哪裡不夠，下面一場一張。
import { decoded, h } from '../core/dom.js'
import { hear } from '../core/host.js'
import { back, backLabel, go } from '../core/router.js'
import { play, SPRING } from '../core/motion.js'
import { big, when } from '../core/format.js'
import { tier } from '../ui/controls.js'
import { fact } from '../ui/detail.js'
import { ending, kda, played, score, slashed, tell } from '../ui/games.js'
import { beaten, follow, grade, leaving } from '../ui/own.js'
import { AXES, book, gradeOf } from '../ui/stand.js'
import { radar } from '../ui/radar.js'

export default async function page({ id }) {
  const [b] = await Promise.all([book(id), decoded(`/api/splash/${id}`)]), me = b.champions[id]
  if (!me) throw new Error('這個版本沒有這位英雄')
  const own = played(b.games).filter(g => g.champion === Number(id)), told = own.filter(g => g.score), mean = f => told.reduce((n, g) => n + f(g.score), 0) / told.length
  const role = b.roles[b.roleOf(id)].name, rise = (el, wait, far = 14) => play(el, [{ opacity: 0, transform: `translateY(${far}px)` }, { opacity: 1, transform: 'none' }], 420, wait)

  const splash = h('div', { class: 'splash', 'aria-hidden': 'true', style: { 'background-image': `url(/api/splash/${id})` } })
  splash.style.viewTransitionName = 'art'
  const about = h('p'), mark = h('div', { class: 'poster-mark' }), web = h('div', { class: 'poster-web' })
  const cards = own.map(g => {
    const s = g.score
    return h('button', { class: 'play-card', type: 'button', data: { result: g.result }, 'aria-label': [ending(g), s && [s.kills, s.deaths, s.assists].join(' / '), when(g.at)].filter(Boolean).join('，'), onClick: () => go('/games', { focus: String(g.id) }) },
      h('span', { class: 'play-mark' }), h('b', { class: 'num' }, s ? slashed(s) : ending(g)), h('span', null, h('span', null, when(g.at)), h('span', { class: 'num' }, s ? big(s.damage) : '')))
  })
  const el = h('div', { class: 'page own poster' },
    h('header', { class: 'hero' }, splash, h('button', { class: 'btn quiet back', type: 'button', onClick: back }, backLabel()),
      h('div', { class: 'poster-top' }, web, h('div', { class: 'poster-say' }, h('h1', null, me.name), about, mark)),
      h('div', { class: 'facts' }, own.length ? fact('戰績', tell(score(own))) : null, told.length ? [fact('KDA', kda(own).toFixed(2)), fact('擊殺 / 陣亡 / 助攻', slashed({ kills: mean(s => s.kills).toFixed(1), deaths: mean(s => s.deaths).toFixed(1), assists: mean(s => s.assists).toFixed(1) })), fact('平均傷害', big(Math.round(mean(s => s.damage))))] : null)),
    own.length ? h('section', { class: 'play-cards' }, cards) : h('p', { class: 'games-none' }, '還沒有這位英雄的場次。'))

  let shape = null, level = null
  /** 大家的平均到了才有評級和雷達圖，先畫空的框 */
  function stand() {
    const s = own.length ? b.standOf(id, own) : null
    if (shape && !s) return false
    if (s) {
      about.textContent = `${role}，和 ${big(b.norms[id].games)}場比`
      mark.replaceChildren(level = tier(gradeOf(s.place)), h('span', null, '贏過 ', h('b', { class: 'num' }, `${beaten(s.place)}%`)))
      own.forEach((g, i) => { const p = s.marks.get(g.id); if (p != null) cards[i].firstChild.replaceChildren(grade(p)) })
    } else about.textContent = own.length ? `${role}，還沒拿到大家的數據` : role
    web.replaceChildren(shape = radar(s?.axes ?? Object.values(AXES).map(a => ({ name: a.name, weight: 0, place: null }))))
    return !!s
  }
  const reveal = wait => {
    shape.enter(wait)
    if (level) play(level, [{ opacity: 0, transform: 'scale(1.9)' }, { opacity: 1, transform: 'none' }], 620, wait + 260, SPRING)
  }
  let known = stand()
  const offs = [follow(b), hear('norms', async () => { if (known) return; await b.again(); if (!known && (known = stand())) reveal(0) })]
  return {
    el, title: me.name, dispose: () => { for (const off of offs) off(); leaving(id) },
    entered: moved => { const wait = moved ? 300 : 120; reveal(wait); cards.slice(0, 24).forEach((n, i) => rise(n, wait + 420 + i * 60, 18)) },
  }
}
