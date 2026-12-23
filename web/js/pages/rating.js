// 隱藏分：自己的走勢、最近同場的人、這個分數準不準。
import { h, append } from '../core/dom.js'
import { api, res, state, onChange } from '../core/data.js'
import { hear } from '../core/host.js'
import { flip } from '../core/motion.js'
import { go } from '../core/router.js'
import { field, section } from '../ui/controls.js'
import { tooltip } from '../ui/tooltip.js'
import { HIDDEN_AWAY, MIDDLE, onTrial, ratedAxis, ratedRow, standing, trialTag } from '../ui/rated.js'
import { int, pct, when } from '../core/format.js'

export const tellMatch = champions => p => [h('b', null, `${Math.round(p.score)} ±${Math.round(p.error)}`), h('span', null, `${when(p.at)}用${champions[p.championId]?.name || '未知英雄'}${p.win ? '贏' : '輸'}了一場`)]

function mine(d, champions) {
  if (!d.me) return h('div', { class: 'none-yet' }, h('p', null, '登入英雄聯盟後，會讀你最近 20 場大混戰'))
  return standing(d.me.player, d.me.history, tellMatch(champions))
}

const VERDICT = {
  few: '還不知道。紀錄不夠檢驗，通常打 30 到 60 場之後才看得出來，分數先當參考。',
  unsure: '還不能確定。紀錄夠檢驗了，但結果分不出準不準，分數先當參考。有新的對局會再檢查一次。',
  passed: '通過檢驗，分數高低和遊戲的配對對得上。它還是推估的：兩個人的差距比誤差小的時候，不能說誰比較強。',
  failed: `${HIDDEN_AWAY}有新的對局會再檢查一次。`,
}
function check(c, stored) {
  const facts = [
    c.correlation != null && ['同場的人分數有多像', c.correlation.toFixed(2), '0 是沒有關係，1 是完全一樣'],
    c.strongerWins != null && ['分數高的一隊贏了', `${pct(c.strongerWins, 0)}%`, '亂猜是 50%'],
  ].filter(Boolean)
  return h('details', { class: 'block fold', id: 'check' }, h('summary', null, h('h2', null, '這個分數準不準')), h('div', { class: 'sources' },
    h('p', { class: 'verdict' }, VERDICT[c.status]),
    h('p', null, '分數是從對戰紀錄推估的，不是 Riot 的真實數字。'),
    facts.length ? h('dl', { class: 'proof' }, facts.map(([name, value, why]) => h('div', null, h('dt', null, name), h('dd', { class: 'num' }, value), h('dd', null, why)))) : null,
    h('p', null, `檢驗的方法：遊戲會把實力接近的人排在一起，所以只用每個人「別場」的紀錄算分，再看同場的人像不像。${c.pairs ? `目前有 ${int(c.pairs)} 對、${int(c.days)} 天的紀錄可以比。` : ''}`),
    h('p', { class: 'num' }, `這台電腦存了 ${int(stored.matches)} 場、${int(stored.players)} 位玩家的紀錄，不會上傳。`)))
}

export default async function rating() {
  const champions = await res('champions')
  const top = h('div'), list = h('div', { class: 'met-list' }), foot = h('div'), axis = h('div'), say = h('p', { class: 'note' }), trial = trialTag()
  const guess = tooltip(h('span', { class: 'trial', tabindex: '0' }, '推估'), () => h('p', null, '從對戰紀錄推估的，不是 Riot 的真實數字。'))
  const more = h('p', { class: 'note', hidden: !!state.idleFill }, '想要更準，可以打開', h('button', { type: 'button', class: 'textlink', onClick: () => go('/settings') }, '閒時補資料'))
  let data, found = null, turn = 0

  function people() {
    const me = data.me?.player.rating
    const rows = found ?? data.recent
    const scored = rows.some(p => p.rating)
    axis.replaceChildren(scored ? ratedAxis(me ? `你 ${Math.round(me.score)}` : `中間 ${MIDDLE}`) : '')
    list.classList.toggle('no-line', !scored)
    flip(list, () => list.replaceChildren(...rows.map(p => ratedRow(p, me?.score ?? MIDDLE, me?.error))))
    say.textContent = rows.length ? '' : found ? '找不到。這裡只查得到跟你同場過的人。' : '打完一場之後，同場的人會出現在這裡。'
  }
  async function find(q) {
    const my = ++turn
    history.replaceState({ ...history.state, q }, '')
    const r = q ? (await api(`rating/find?q=${encodeURIComponent(q)}`).catch(() => ({ players: [] }))).players : null
    if (my === turn) { found = r; people() }
  }
  async function load() {
    data = await api('rating/overview')
    trial.hidden = !onTrial(data.check)
    guess.hidden = !trial.hidden
    top.replaceChildren(mine(data, champions))
    people()
    foot.replaceChildren(check(data.check, data.stored))
  }
  const search = field({ label: '找玩家', placeholder: '找同場過的玩家', onInput: find })
  const q = history.state?.q
  await load()
  if (q) { search.querySelector('input').value = q; await find(q) }
  const off = hear('rating', () => load().catch(() => {})), off2 = onChange(() => { more.hidden = !!state.idleFill })
  return {
    el: append(h('div', { class: 'page rating' }), [h('h1', null, '隱藏分', trial, guess),
      top, section('met', '最近同場的人', search, axis, list, say), foot, more]),
    dispose: () => { off(); off2() },
  }
}
