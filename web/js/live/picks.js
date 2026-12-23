// 選角：開局的兩三張卡，和選定之後「手上的加候補席」那一排。數字都是主程式算好送來的，和客戶端上的浮窗同一份。
import { h, img } from '../core/dom.js'
import { RATINGS } from '../core/features.js'
import { link } from '../core/router.js'
import { glide, play } from '../core/motion.js'
import { tooltip } from '../ui/tooltip.js'
import { pct } from '../core/format.js'

// T0～T4 的金屬色和浮窗同一組，順序照「從夯到拉」排行圖的慣例
export const metal = t => (t ? h('b', { class: `metal m${t[1]}` }, t) : null)
export const rate = v => (v == null ? null : h('span', { class: 'num rate' }, pct(v), h('small', null, '%')))
export const art = id => h('span', { class: 'art', 'aria-hidden': 'true', style: { 'background-image': `url(/api/splash/${id})` } })

// 現在的隊友還缺什麼，推薦的那位多半就是補這個
const LACKS = { physical: '物理傷害', magic: '魔法傷害', frontline: '前排', wave_clear: '清線', cc: '控場', engage: '開戰', damage: '輸出', poke: '消耗', sustain: '續航' }
function missing() {
  const what = h('b'), el = tooltip(h('p', { class: 'lacks', hidden: true }, '隊友缺', what), () => h('p', null, '照 AramMeta 的台服陣容資料推估，不分高低分段。'))
  el.update = lacks => { el.hidden = !lacks.length; what.textContent = lacks.map(k => LACKS[k]).filter(Boolean).join('、') }
  return el
}

/** 隊友換成誰會更搭：掛在他頭像角落的小頭像，指著他才出現（live.css 的 .swap）。沒有就是空的，不占位置。 */
export function better(champions) {
  const el = h('span', { class: 'swap', hidden: true })
  let drawn = 0
  el.update = c => {
    const info = champions[c?.id], id = info ? c.id : 0
    if (id === drawn) return
    drawn = id
    el.hidden = !id
    el.replaceChildren(...(id ? [img(info.icon, 24, `換${info.name}更搭`)] : []))
  }
  return el
}

export function deal(champions) {
  const row = h('div', { class: 'deal' }), lack = missing(), el = h('div', { class: 'picking', hidden: true }, lack, row)
  let drawn = ''
  el.update = (cards, lacks = []) => {
    lack.update(lacks)
    const now = JSON.stringify(cards)
    if (now === drawn) return   // 隊友的分數會陸續送來，卡片沒變就不重畫，免得正要點的那張被換掉
    const seen = new Set(JSON.parse(drawn || '[]').map(c => c.id))
    drawn = now
    el.hidden = !cards.length
    row.replaceChildren(...cards.map(c => {
      const info = champions[c.id], best = c.best && cards.length > 1, name = info?.name ?? c.name ?? '沒看過的英雄'
      const words = [name, c.tier, c.winRate != null && `勝率 ${pct(c.winRate)}%`, best && (c.fits ? '最配現在的隊友' : '這幾張裡最高')].filter(Boolean).join('，')
      const card = h(info ? 'a' : 'div', { class: `deal-card${best ? ' best' : ''}`, 'aria-label': words }, info && art(c.id), metal(c.tier), h('strong', { style: { '--n': name.length } }, name), rate(c.winRate), best && c.fits && h('span', { class: 'fits' }, '最配隊友'))
      return info ? link(card, `/champions/${c.id}`) : card
    }))
    cards.forEach((c, i) => { if (!seen.has(c.id)) play(row.children[i], [{ opacity: 0, transform: 'translateY(18px)', offset: 0 }], 520, i * 70) })
  }
  return el
}

// 一格：T 級、頭像、勝率
export function seat(champions, n, c, held) {
  const info = champions[c.id]
  if (!n) {
    const pic = info && img(info.icon, 44)
    n = h(info ? 'a' : 'span', { class: 'seat' }, h('span'), h('span', { class: 'seat-face' }, pic || h('span', { class: 'ico missing' }, '？')), h('span', { class: 'seat-rate num' }))
    if (info) tooltip(link(n, `/champions/${c.id}`, pic), () => [h('strong', null, info.name), h('p', null, n.about), n.tip && h('p', { class: 'num' }, n.tip[0], n.tip[1] && `　${n.tip[1]}`, n.tip[2] != null && `　${pct(n.tip[2])}%`)].filter(Boolean))
  }
  n.className = `seat${held ? ' held' : ''}${c.best ? ' best' : ''}`
  n.firstChild.className = `seat-tier${c.tier ? ` m${c.tier[1]}` : ''}`
  n.firstChild.textContent = c.tier ?? ''
  n.lastChild.textContent = c.winRate == null ? '—' : pct(c.winRate)
  n.about = c.winRate == null ? '這個版本還沒有統計' : `勝率 ${pct(c.winRate)}%`
  n.setAttribute('aria-label', `${held ? '手上的' : ''}${info?.name ?? c.name ?? '沒看過的英雄'}，${c.tier ? `${c.tier}，` : ''}${n.about}`)
  return n
}

// 沒在打的時候放這一版最強的幾位
export const tops = (champions, list) => h('section', { class: 'tops', id: 'tops', hidden: true }, h('header', null, h('h2', null, link(h('a', null, '這版最強的'), '/champions'))),
  h('div', { class: 'seats' }, list.filter(c => champions[c.id]).slice(0, RATINGS ? 12 : 28).map(c => seat(champions, null, c))))

// 連手上那位一起照勝率由低到高排成一排，比手上弱的變暗：還亮著的都比手上的好
export function lineup(champions) {
  const row = h('div', { class: 'seats' }), nodes = new Map(), lack = missing()
  const el = h('section', { class: 'lineup', id: 'bench', hidden: true }, h('header', null, h('h2', null, '候補席'), lack), row)
  let drawn = ''

  const place = (c, held) => { const n = seat(champions, nodes.get(c.id), c, held); nodes.set(c.id, n); return n }
  el.update = (mine, bench, lacks = []) => {
    lack.update(lacks)
    const now = JSON.stringify([mine, bench])
    if (now === drawn) return
    drawn = now
    el.hidden = !bench.length
    if (!bench.length) return
    const all = [mine, ...bench].filter(Boolean).sort((a, b) => (a.winRate ?? -1) - (b.winRate ?? -1)), at = all.indexOf(mine)
    glide(row, () => row.replaceChildren(...all.map((c, i) => place(c, i === at))))
    all.forEach((c, i) => nodes.get(c.id).classList.toggle('low', i < at && !c.best))
  }
  return el
}
