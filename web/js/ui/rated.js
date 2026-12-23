// 隱藏分共用的畫法與說法：一位玩家一列、一個人的現況、一條分數走勢、兩隊誰強。
import { h } from '../core/dom.js'
import { go } from '../core/router.js'
import { roll, still } from '../core/motion.js'
import { int, pct, when } from '../core/format.js'
import { fact } from './detail.js'
import { tooltip } from './tooltip.js'

export const MIDDLE = 1500 // 所有玩家的中間
const SURE = { low: '把握低', mid: '把握普通', high: '把握高' }
const SPAN = 400           // 線的左右各代表幾分
const clamp = (v, m) => Math.max(-m, Math.min(m, v))
export const HIDDEN_AWAY = '檢驗沒過，先把分數收起來，只看戰績。'

// 還沒通過自我檢驗之前，有分數的地方都要標
export const trialTag = () => tooltip(h('span', { class: 'trial', tabindex: '0' }, '試算中'), () => h('p', null, '還沒累積到能檢驗的場次，先當參考。'))
export const onTrial = check => ['few', 'unsure'].includes(check?.status)

const recentRate = c => c.recent.reduce((a, w) => a + w, 0) / c.recent.length
const SHORT = { hidden: '不查', loading: '計算中', private: '戰績不公開', error: '這次沒查到' }
const LONG = { few: '場次太少，還估不準', private: '他把戰績設成不公開', error: '這次沒查到，下次同場會再查', hidden: '名字已隱藏的人不查', off: '檢驗沒過，先把分數收起來' }
// 沒有分數的人寫什麼：有戰績就寫最近勝率，沒有才說原因。浮窗（RatingsView.Reason）也是這樣
export function noScore(p) {
  if (p.record?.recent.length && p.ratingState !== 'loading') return `近 ${p.record.recent.length} 場 ${pct(recentRate(p.record), 0)}%`
  return SHORT[p.ratingState] || '沒有資料'
}
export const noScoreWhy = p => LONG[p.ratingState]

// 差距比兩邊合起來的誤差還小，就不分高下；少一隊的平均就不說。浮窗（RatingsView.Compare）是同一個算法
export function compareTeams(teams) {
  const mine = teams.find(t => t.mine)?.rating, their = teams.find(t => !t.mine)?.rating
  if (!mine || !their) return ''
  const gap = mine.score - their.score
  return Math.abs(gap) < Math.hypot(mine.error, their.error) ? '兩隊差不多強' : `${gap > 0 ? '我方' : '對面'}平均高 ${Math.round(Math.abs(gap))} 分`
}

export const strip = recent => h('span', { class: 'strip', role: 'img', 'aria-label': `最近 ${recent.length} 場贏 ${recent.filter(Boolean).length} 場` }, recent.slice(-20).map(w => h('i', { class: w ? 'w' : 'l' })))

// base 是那條線代表的分數，baseError 是它自己的誤差（拿來比的那個人也是估的）
export function ratedRow(p, base, baseError = 0) {
  const r = p.rating, d = r ? r.score - base : 0
  const plot = h('div', { class: `dev${r ? (d >= 0 ? ' up' : ' down') + (Math.hypot(r.error, baseError) > Math.abs(d) ? ' weak' : '') : ' none'}`, style: { '--v': r ? clamp(d / SPAN, 1).toFixed(3) : 0, '--e': r ? Math.min(1, r.error / SPAN).toFixed(3) : 0 } }, h('i', { class: 'ci' }), h('i', { class: 'stem' }), h('i', { class: 'pt' }, h('b')))
  return h('button', { type: 'button', class: 'duel-row met', onClick: () => go(`/rating/${encodeURIComponent(p.key)}`) },
    h('span', { class: 'duel-name' }, h('span', null, p.name || '玩家'), h('small', { class: 'num' }, `同場 ${p.seen} 次`)),
    plot,
    h('span', { class: 'duel-score' }, r ? h('b', { class: 'num' }, String(Math.round(r.score))) : null, h('small', { class: 'num' }, r ? `±${Math.round(r.error)}` : noScore(p))),
    p.record ? strip(p.record.recent) : h('span'),
    h('span', { class: 'duel-champ num' }, p.lastSeen ? when(p.lastSeen) : ''))
}
export const ratedAxis = label => h('div', { class: 'duel-axis num met', 'aria-hidden': 'true' }, h('span'), h('div', null, h('span', { style: { left: '0%' } }, `−${SPAN}`), h('span', { class: 'mid', style: { left: '50%' } }, label), h('span', { style: { left: '100%' } }, `+${SPAN}`)))

// 走勢：橫線是所有玩家的中間，淡色帶是誤差。指到哪一場，上面那行字就說哪一場。
export function scoreLine(history, tell) {
  const H = 190, PAD = 12, NS = 'http://www.w3.org/2000/svg'
  const svg = document.createElementNS(NS, 'svg')
  svg.setAttribute('aria-hidden', 'true')
  const top = Math.max(200, ...history.map(p => Math.abs(p.score - MIDDLE) + p.error))
  const say = h('p', { class: 'say num', 'aria-live': 'polite' })
  const cross = h('i', { class: 'cross' }), dot = h('i', { class: 'here' })
  const plot = h('div', { class: 'scores', tabindex: '0', role: 'img', 'aria-label': `最近 ${history.length} 場的分數走勢，左右鍵看每一場`, style: { height: `${H}px` } },
    svg, h('i', { class: 'middle' }), h('small', { class: `middle-tag num${history[0].score < MIDDLE ? ' over' : ''}` }, `中間 ${MIDDLE}`), cross, dot)
  const ticks = h('div', { class: 'ticks', 'aria-hidden': 'true' }, history.map(p => h('i', { class: p.win ? 'w' : 'l' })))
  const el = h('div', { class: 'score-line' }, say, plot, ticks)
  let W = 0, at = history.length - 1, shown = false
  const x = i => (history.length < 2 ? W / 2 : (i + .5) / history.length * W)
  const y = s => H / 2 - clamp((s - MIDDLE) / top, 1) * (H / 2 - PAD)

  function pick(i) {
    at = i
    say.replaceChildren(...tell(history[i]))
    cross.style.transform = `translateX(${x(i)}px)`
    dot.style.transform = `translate(${x(i)}px, ${y(history[i].score)}px)`
    for (const n of ticks.querySelectorAll('.on')) n.classList.remove('on')
    ticks.children[i].classList.add('on')
  }
  function paint() {
    if (!W) return
    svg.setAttribute('viewBox', `0 0 ${W} ${H}`)
    const line = history.map((p, i) => `${i ? 'L' : 'M'}${x(i).toFixed(1)} ${y(p.score).toFixed(1)}`).join('')
    const band = history.map((p, i) => `${i ? 'L' : 'M'}${x(i).toFixed(1)} ${y(p.score + p.error).toFixed(1)}`).join('') + history.map((p, i) => `L${x(i).toFixed(1)} ${y(p.score - p.error).toFixed(1)}`).reverse().join('') + 'Z'
    svg.innerHTML = `<path class="band" d="${band}"/><path class="curve" d="${line}"/>`
    pick(at)
    if (shown || still()) return
    shown = true
    svg.animate([{ clipPath: 'inset(0 100% 0 0)' }, { clipPath: 'inset(0 0 0 0)' }], { duration: 900, easing: 'cubic-bezier(.2,.8,.2,1)' })
  }
  new ResizeObserver(([e]) => { W = Math.round(e.contentRect.width); paint() }).observe(plot)
  plot.addEventListener('pointermove', e => pick(Math.max(0, Math.min(history.length - 1, Math.floor((e.clientX - plot.getBoundingClientRect().left) / W * history.length)))))
  plot.addEventListener('pointerleave', () => pick(history.length - 1))
  plot.addEventListener('keydown', e => {
    const step = { ArrowLeft: -1, ArrowRight: 1 }[e.key]
    if (step) { e.preventDefault(); pick(Math.max(0, Math.min(history.length - 1, at + step))) }
  })
  return el
}

// 一個人的現況：有分數就放大它和走勢；沒有就說原因，只給戰績
export function standing(p, history, tell) {
  const { rating: r, record: c } = p
  return h('div', { class: 'score-top' }, r ? scoreHero(r) : h('p', { class: 'score-none' }, `${LONG[p.ratingState] || LONG.few}。`),
    c ? h('div', { class: 'facts' },
      c.recent.length ? fact('最近勝率', `${pct(recentRate(c), 0)}%`, `${c.recent.length} 場`) : null,
      fact(r ? '拿來算的場次' : '存下來的場次', int(c.games), r ? SURE[r.coverage] : ''),
      h('div', { class: 'fact-strip' }, strip(c.recent))) : null,
    r && history.length > 1 ? scoreLine(history, tell) : null)
}

function scoreHero(r) {
  const n = h('b', { class: 'num' })
  roll(n, MIDDLE, v => String(Math.round(v)))
  requestAnimationFrame(() => roll(n, r.score, v => String(Math.round(v)), 700))
  return h('div', { class: 'score-hero' }, n, h('small', { class: 'num' }, `±${Math.round(r.error)}`), h('p', null, `大約贏過 ${Math.round(r.percentile * 100)}% 的玩家`))
}
