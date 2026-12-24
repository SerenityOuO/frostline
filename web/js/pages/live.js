// 對局：主畫面。客戶端走到哪，這裡就換成那個時候要看的東西，不用按。資料由主程式推送，這裡只負責排。
// 使用者不要小字：畫面上只放名稱、評級、數字、圖示和能按的東西，不寫說明。
import { h } from '../core/dom.js'
import { api, avg, onChange, res, set, state } from '../core/data.js'
import { hear } from '../core/host.js'
import { link } from '../core/router.js'
import { play } from '../core/motion.js'
import { toggle } from '../ui/controls.js'
import { has } from '../ui/sites.js'
import { tooltip } from '../ui/tooltip.js'
import { twCredit } from '../ui/things.js'
import { art, deal, lineup, metal, rate, tops } from '../live/picks.js'
import { plan } from '../live/plan.js'
import { crowd } from '../live/crowd.js'
import { duel } from '../live/duel.js'
import { rest } from '../live/rest.js'
import { mates } from '../live/mates.js'
import { RATINGS } from '../core/features.js'
import { recent } from '../ui/games.js'

const PHASE = { offline: '等你打開遊戲', idle: '等你開局', lobby: '在房間裡', queue: '配對中', ready: '找到對局了', select: '選角中', loading: '載入中', game: '對局進行中', ended: '打完了' }
const RESTING = ['offline', 'idle', 'lobby', 'queue', 'ready', 'ended']
const wide = matchMedia('(min-width: 1200px)')   // 夠寬才放得下十人表，和 live.css 的兩欄版面同一個界線

// 手上這位：整片的英雄圖、名字、T 級、勝率
function hero(champions, ranks) {
  const el = h('a', { class: 'lead', id: 'lead', hidden: true })
  let drawn = ''
  el.update = (id, known) => {
    const info = champions[id], c = known?.winRate != null ? known : ranks.get(id), now = `${id}|${c?.tier}|${c?.winRate}`
    el.hidden = !info
    if (!info || now === drawn) return
    const swapped = drawn && !drawn.startsWith(`${id}|`)
    drawn = now
    const next = [art(id), h('span', { class: 'lead-name' }, h('strong', { style: { '--n': info.name.length } }, info.name)), h('span', { class: 'lead-rate' }, metal(c?.tier), rate(c?.winRate))]
    el.replaceChildren(...next)
    el.onclick = null
    link(el, `/champions/${id}`)
    if (swapped) { play(next[0], [{ opacity: 0, transform: 'scale(1.06)' }, { opacity: .9, transform: 'none' }], 700); play(next[1], [{ opacity: 0, transform: 'translateX(-14px)' }, { opacity: 1, transform: 'none' }], 420, 60) }
  }
  return el
}

export default async function live() {
  let now = { phase: 'offline' }, result = null
  const [champions, augments, items, ranking] = await Promise.all([res('champions'), res('augments'), res('items'), avg('champions').catch(() => ({ champions: [] }))])
  const title = h('h1'), auto = toggle({ label: '自動接受對戰', value: !!state.autoAccept, onChange: v => set({ autoAccept: v }) })
  const me = hero(champions, new Map(ranking.champions.map(c => [c.id, c]))), cards = deal(champions), bench = lineup(champions), advice = plan({ items, augments })
  const team = RATINGS ? null : mates(champions), small = RATINGS && crowd(champions), table = RATINGS && duel(champions), mine = RATINGS && rest(champions, r => { result = r; head() }), strong = tops(champions, ranking.champions), lately = recent(champions, r => { if (!RATINGS) { result = r; head() } })
  const credit = twCredit(), ranked = has(ranking.champions, 'arammeta')   // AramMeta 的條款：用到它的數字就要標
  const el = h('div', { class: `page live${RATINGS ? '' : ' plain'}` },
    h('header', { class: 'live-head' }, title),
    h('div', { class: 'live-main' }, me, cards, bench, team, RATINGS && advice.kit, mine, strong, lately), h('div', { class: 'live-side' }, !RATINGS && advice.kit, advice.hexes, small, table),
    h('footer', { class: 'live-foot' }, tooltip(h('label', null, '自動接受', auto), () => h('p', null, '中風險：它會替你按客戶端的按鈕，人不在也會按。')), credit))

  function head() {
    title.textContent = now.supported === false ? '這場不是大混戰' : now.phase === 'ended' && result ? (result.win ? '贏了' : '輸了') : PHASE[now.phase] ?? PHASE.offline
  }
  function draw(d) {
    now = d
    const teams = d.teams ?? [], held = teams.find(t => t.mine)?.players.find(p => p.me), dealt = d.cards ?? []
    const id = d.supported === false || dealt.length || d.phase === 'ended' ? 0 : held?.championId ?? 0
    el.dataset.phase = d.phase
    el.classList.toggle('busy', !!(id || dealt.length))
    me.update(id, held?.champion)
    cards.update(dealt, d.lacks)
    bench.update(id ? held.champion : null, dealt.length ? [] : d.bench ?? [], d.lacks)
    advice.update(id, d)
    const paired = [...dealt, ...d.bench ?? [], ...teams.flatMap(t => t.players).flatMap(p => [p.champion, p.swap])].some(c => c?.fits) || teams.some(t => t.players.some(p => p.swap))
    credit.hidden = !ranked && !d.foes && !paired
    if (RATINGS) {
      small.update(wide.matches ? [] : teams, d.trust)
      table.update(wide.matches ? teams : [], d.trust)
      mine.update(RESTING.includes(d.phase), held?.championId)
    } else team.update(d.phase === 'select' ? teams.find(t => t.mine)?.players : [])
    strong.hidden = !RESTING.includes(d.phase) || RATINGS && d.phase === 'ended' || !ranking.champions.length
    lately.update(RESTING.includes(d.phase))
    head()
  }
  draw(await api('live').catch(() => ({ phase: 'offline' })))
  const again = () => draw(now), off = [hear('live', draw), onChange(p => { if ('autoAccept' in p) auto.set(p.autoAccept) }), mine && mine.dispose, lately.dispose].filter(Boolean)
  wide.addEventListener('change', again)
  return { el, dispose: () => { off.forEach(f => f()); wide.removeEventListener('change', again) } }
}
