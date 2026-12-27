// 戰績：自己打過的每一場。最上面是贏幾成、排在同一條線上；再來是常玩的英雄、哪張海克斯贏得多；下面一場一列，點開看兩隊。
// 按一張海克斯，等於替你把名字打進搜尋框，只看有它的場次；再按一次放開。按一位英雄去看他的分析，標題旁邊是生涯和成就。
// 小視窗只有這一頁：按英雄也是只看他的場次，右上角留著四個個人紀錄。
// 「近 20 場」和「全部」按了整頁一起換；只有個人紀錄（最高傷害那幾個）一直看全部。
import { append, arrange, h, sign } from '../core/dom.js'
import { api, res } from '../core/data.js'
import { small } from '../core/features.js'
import { hear } from '../core/host.js'
import { go } from '../core/router.js'
import { flip, play, roll, still, EASE } from '../core/motion.js'
import { big, clock, int, pct, when } from '../core/format.js'
import { field, segmented } from '../ui/controls.js'
import { augFace, itemFace } from '../ui/things.js'
import { tooltip } from '../ui/tooltip.js'
import { bests, ending, face, kda, marks, played, score, settling, slashed, tally, tell, time, trail } from '../ui/games.js'
import { afterPoster, badge as portrait, cameFrom, tabs, tie, untie } from '../ui/own.js'
import { whose } from '../ui/whose.js'

const PAGE = 20, RECENT = 20   // 一次列幾場；「近 20 場」是幾場
const ENOUGH = 10              // 同一張海克斯選過這麼多場才寫勝率，不然只寫幾勝幾敗，不把幾場的運氣講成結論
const MARKS = 3                // 一列最多寫幾個特別的地方，其他的點開看
const SIGNS = {
  damage: ['M13.6 2.4 6.9 9.1', 'M13.6 2.4h-3.2L4.8 8M13.6 2.4v3.2L8 11.2', 'M3.4 8.2l4.4 4.4M5.2 10.8l-2.8 2.8'],
  taken: ['M8 1.8l5.2 1.9v4.1c0 3.1-2.1 5.3-5.2 6.4-3.1-1.1-5.2-3.3-5.2-6.4V3.7z'],
  healed: ['M8 2.8v10.4M2.8 8h10.4'],
  held: ['M8 1.8v12.4M2.6 4.9l10.8 6.2M13.4 4.9 2.6 11.1'],
  towers: ['M3.2 2.4v3.8h9.6V2.4M6.4 2.4v1.8M9.6 2.4v1.8', 'M4.8 6.2V13.6M11.2 6.2V13.6M2.8 13.6h10.4'],
  alive: ['M8 13.4S2.4 10.2 2.4 6.3A2.9 2.9 0 0 1 8 5.1a2.9 2.9 0 0 1 5.6 1.2C13.6 10.2 8 13.4 8 13.4z'],
}

/** 一排圖示，每一個下面是幾勝幾敗。只放得下一排，其他的按了才展開。away：不在這裡展開，去看全部的那一頁 */
function favorites(title, unit, name, pic, choose, away = null) {
  const rows = h('div', { class: 'favs' }), nodes = new Map(), more = h('button', { class: 'btn quiet more', type: 'button', onClick: () => { if (away?.()) return; open = !open; draw() } })
  const el = h('section', { class: 'favs-block' }, h('header', null, h('h2', null, title), more), rows)
  let groups = [], chosen = null, open = false, room = 5, met = false, many = 0
  new ResizeObserver(() => {
    if (!rows.clientWidth) return
    const now = getComputedStyle(rows).gridTemplateColumns.split(' ').length   // 一排放得下幾個，由 games.css 決定
    if (now !== room) { room = now; draw() }
    if (met) return
    met = true   // 第一次看到：一個一個帶出來，勝敗的那一條再拉開
    for (const [i, node] of [...rows.children].entries()) {
      play(node, [{ opacity: 0, transform: 'translateY(14px)' }, { opacity: 1, transform: 'none' }], 420, 140 + i * 45)
      play(node.querySelector('.fav-bar'), [{ transform: 'scaleX(0)' }, { transform: 'none' }], 620, 300 + i * 45)
    }
  }).observe(rows)

  const one = key => {
    const won = h('i', { class: 'won' }), lost = h('i', { class: 'lost' }), say = h('span', { class: 'num fav-say' })
    const icon = pic(key), node = h('button', { class: 'fav', type: 'button', onClick: () => choose(name(key), key, icon) }, icon, h('span', { class: 'fav-name' }, name(key)), h('span', { class: 'fav-bar' }, won, lost), say)
    node.set = g => {
      won.style.flexGrow = g.won; lost.style.flexGrow = g.lost
      say.textContent = g.won + g.lost >= ENOUGH ? `${pct(g.won / (g.won + g.lost), 0)}%，${g.won + g.lost} 場` : tell(g)
      node.setAttribute('aria-pressed', name(key) === chosen)
    }
    return node
  }
  function draw() {
    flip(rows, () => arrange(rows, (open ? groups : groups.slice(0, room)).map(g => {
      if (!nodes.has(g.key)) nodes.set(g.key, one(g.key))
      nodes.get(g.key).set(g)
      return nodes.get(g.key)
    })))
    more.hidden = groups.length <= room && many <= room
    more.textContent = open ? '收起來' : `全部 ${many} ${unit}`
    el.hidden = !groups.length
    el.classList.toggle('chosen', groups.some(g => name(g.key) === chosen))
  }
  el.update = (found, now, all = found.length) => { groups = found; chosen = now; many = all; draw() }
  return el
}

export default async function games() {
  const [champions, augments, items, styles, first] = await Promise.all([res('champions'), res('augments'), res('items'), res('archetypes').catch(() => ({})), api('games')])
  let all = first.games, shown = PAGE
  const want = { result: '', text: '', ...history.state?.want }   // 記在這一頁的紀錄上：看完一位英雄再返回，篩選還在
  const nodes = new Map(), days = new Map()
  const opened = new Set(), tables = new Map()   // 點開的那幾場；兩隊的數字拿過就不用再拿

  // ── 看近 20 場還是全部，記得上次選的。打過的還不到那麼多場就不用選 ──
  let span = localStorage.getItem('games') === 'all' ? 'all' : 'recent'
  const plenty = () => played(all).length > RECENT
  const pool = () => span === 'recent' && plenty() ? all.slice(0, all.indexOf(played(all)[RECENT - 1]) + 1) : all
  const spans = segmented({ label: '看哪些場次', value: span, options: [{ value: 'recent', label: `近 ${RECENT} 場` }, { value: 'all', label: '全部' }], onChange: v => { look(v); again() } })
  function look(v) { localStorage.setItem('games', span = v); spans.set(v) }

  // ── 最上面：贏幾成 ──
  const rate = h('b', { class: 'num', data: afterPoster() ? null : { v: 0 } }), many = h('h2'), total = h('span', { class: 'num games-total' }), mean = h('span', { class: 'num' })
  const line = trail(champions, styles, g => find(g.id), RECENT, true), whole = trail(champions, styles, g => find(g.id), 0, true)   // 全部的那一條放不下，前面的往左淡出去
  const form = h('section', { class: 'form' }, h('div', { class: 'form-say' }, many, spans, h('p', { class: 'form-rate won-part' }, rate, h('small', null, '%')), h('p', null, total, mean)), line, whole)

  // ── 個人紀錄 ──
  const records = h('div', { class: 'records' })
  const record = (name, value, format, g) => {
    const say = h('b', { class: 'num', data: { v: 0 } })
    roll(say, value, format, 900)
    return h('button', { class: 'record', type: 'button', disabled: !g, onClick: () => find(g.id) }, g ? h('span', { class: 'record-face' }, face(champions, g.champion, 40)) : null, h('span', null, say, h('span', null, name)))
  }
  let kept = ''
  function keep() {
    const b = bests(all), now = JSON.stringify([b.damage?.id, b.kills?.id, b.pentas.times, b.wins.games])
    records.hidden = !b.damage
    if (now === kept || !b.damage) return
    kept = now
    records.replaceChildren(record('最高傷害', b.damage.score.damage, int, b.damage), record('最多擊殺', b.kills?.score.kills ?? 0, int, b.kills),
      record('五殺', b.pentas.times, v => `${int(v)} 次`, b.pentas.last), record('最長連勝', b.wins.games, v => `${int(v)} 場`, b.wins.last))
  }

  // ── 中間：英雄、海克斯 ──
  const heroName = id => champions[id]?.name ?? '', augName = id => augments[id]?.name ?? ''
  const heroes = favorites('常玩的英雄', '位', heroName, id => portrait(champions, id, 44), (name, id, icon) => small() ? pick(name) : go(`/mine/${id}`, { shared: icon }), () => !small() && (go('/career', { instead: true }), true))
  const augs = favorites('海克斯勝率', '張', augName, id => augFace(augments, id, 40), pick)
  const lucky = g => (g.won + 1) / (g.won + g.lost + 2)   // 只贏一場的不要排到贏很多場的前面

  // ── 篩選 ──
  const known = new Set([champions, augments].flatMap(Object.values).map(x => x.name))
  const names = g => [heroName(g.champion), ...g.augments.map(augName)]
  const fits = g => (!want.result || g.result === want.result) && (!want.text || names(g).some(n => known.has(want.text) ? n === want.text : n.includes(want.text)))
  const seg = segmented({ label: '輸贏', value: want.result, options: [{ value: '', label: '全部' }, { value: 'win', label: '贏的' }, { value: 'loss', label: '輸的' }], onChange: v => { want.result = v; again() } })
  const search = field({ label: '英雄或海克斯', placeholder: '找英雄或海克斯', onInput: v => { want.text = v; again() } }), input = search.querySelector('input')
  const met = h('span', { class: 'games-met' }), bar = h('div', { class: 'bar games-bar' }, seg, met, h('span', { class: 'grow' }), search)
  input.value = want.text
  const note = () => history.replaceState({ ...history.state, want: { ...want } }, '')
  function again() { shown = PAGE; note(); draw() }
  function pick(name) { input.value = want.text = want.text === name ? '' : name; again() }
  function free() { want.result = want.text = input.value = ''; seg.set(''); note() }

  // ── 一場一列 ──
  const list = h('div', { class: 'games-list' }), more = h('button', { class: 'btn quiet more', type: 'button', onClick: further })
  function further() {
    if (pool().length < all.length) { shown = pool().length; look('all') }   // 從近 20 場往更早的看
    shown += PAGE
    draw()
  }
  const none = h('p', { class: 'games-none' }), ask = whose(champions, take)
  function take(now) { all = now.games; ask.update(now); draw() }
  const el = h('div', { class: 'page games' }, tabs('/games', records), ask, form, h('div', { class: 'halves' }, heroes, augs), bar, none, list, more)

  const augRow = (ids, size) => h('span', { class: 'loadout-augs' }, ids.filter(id => augments[id]).map(id => augFace(augments, id, size)))   // 有時每個人都多一張來源沒有的，不是自己選的
  const itemRow = (ids, size) => h('span', { class: 'loadout-items' }, ids.map(id => itemFace(items, id, size)))
  const badge = m => h('span', { class: m.key === 'multi' ? 'mark-multi' : 'mark-best' }, SIGNS[m.key] ? sign(...SIGNS[m.key]) : null, m.text)

  function card(g) {
    const s = g.score, part = s?.teamDamage ? s.damage / s.teamDamage : null, name = heroName(g.champion)
    const head = h('button', { class: 'game-head', type: 'button', 'aria-expanded': 'false', 'aria-label': [name, ending(g), s ? [s.kills, s.deaths, s.assists].join(' / ') : '', `${when(g.at)} ${time(g.at)}`].filter(Boolean).join('，'),
      onClick: () => toggle(g), onPointerenter: () => tableOf(g) },
      h('span', { class: 'game-over' }, h('b', null, ending(g)), h('span', { class: 'num' }, g.length ? clock(g.length) : '')),
      h('span', { class: 'ico game-face' }, face(champions, g.champion, 50)),
      h('span', { class: 'game-name' }, h('span', null, name), styles[g.style] ? h('span', null, styles[g.style].name) : null),
      h('span', { class: 'game-kda num' }, s ? [h('b', null, slashed(s)), h('span', null, `KDA ${kda([g]).toFixed(2)}`)] : null),
      h('span', { class: 'game-dealt num' }, s ? [h('span', null, h('b', null, big(s.damage)), part == null ? null : h('span', null, `${pct(part, 0)}%`)), part == null ? null
        : tooltip(h('i', { class: 'share', style: { '--p': Math.min(1, part * 2) } }), () => h('p', null, `整隊打了 ${big(s.teamDamage)}，你占 ${pct(part)}%。那條線是五個人平分的 20%。`))] : null),
      h('span', { class: 'game-marks' }, marks(g).slice(0, MARKS).map(badge)),
      h('span', { class: 'loadout' }, augRow(g.augments, 26), itemRow(g.items, 30)),
      h('span', { class: 'num game-time' }, time(g.at)))
    return h('div', { class: 'game', id: `game-${g.id}`, data: { result: g.result ?? '' } }, head)
  }

  // ── 點開 ──
  const tableOf = g => {
    if (!g.score?.teamDamage) return null
    if (!tables.has(g.id)) tables.set(g.id, api(`games/${g.id}`).catch(() => { tables.delete(g.id); return null }))
    return tables.get(g.id)
  }
  function mine(g) {
    const s = g.score, parts = [['物理', s.physical], ['魔法', s.magic], ['真實', s.pure]], whole = parts.reduce((n, [, v]) => n + v, 0) || 1
    const rest = [['承受傷害', int(s.taken)], ['補血', int(s.healed)], ['控場', `${int(s.held)} 秒`], ['拆塔傷害', int(s.towers)], ['金錢', int(s.gold)]]
    return h('div', { class: 'mine' },
      h('div', { class: 'mine-dealt' }, h('p', null, '造成傷害', h('b', { class: 'num' }, int(s.damage))),
        h('div', { class: 'mine-bar' }, parts.map(([, v], i) => v ? h('i', { class: `part${i}`, style: { 'flex-grow': v / whole } }) : null)),
        h('ul', null, parts.map(([name, v], i) => h('li', null, h('i', { class: `part${i}` }), name, h('b', { class: 'num' }, int(v)), h('span', { class: 'num' }, `${pct(v / whole, 0)}%`))))),
      h('dl', { class: 'mine-rest' }, rest.map(([name, v]) => h('div', null, h('dt', null, name), h('dd', { class: 'num' }, v)))),
      marks(g).length > MARKS ? h('div', { class: 'mine-marks' }, marks(g).map(badge)) : null)
  }
  function team(people, me, result, most) {
    const sum = key => people.reduce((n, p) => n + p[key], 0), said = { win: '勝利', loss: '失敗' }[result] ?? (people.includes(me) ? '我方' : '對方')
    return h('section', { class: 'team', data: { result: result ?? '' } },
      h('header', null, h('b', null, said), h('span', { class: 'num' }, slashed({ kills: sum('kills'), deaths: sum('deaths'), assists: sum('assists') }))),
      people.map(p => h('div', { class: p === me ? 'mate me' : 'mate' },
        h('span', { class: 'ico' }, face(champions, p.champion, 32)), h('span', { class: 'mate-name' }, heroName(p.champion)),
        h('span', { class: 'num mate-kda' }, slashed(p)),
        h('span', { class: 'mate-dealt' }, h('i', { style: { '--p': p.damage / most } }), h('span', { class: 'num' }, int(p.damage))),
        h('span', { class: 'loadout' }, augRow(p.augments, 24), itemRow(p.items, 28)))))
  }
  async function inside(g) {
    const table = await tableOf(g), box = h('div', { class: 'game-more' })
    if (g.score) box.append(mine(g))
    if (table) {
      const me = table.fighters[table.me], us = g.result === 'remake' ? null : g.result, them = { win: 'loss', loss: 'win' }[us]
      const most = Math.max(1, ...table.fighters.map(p => p.damage)), side = blue => table.fighters.filter(p => p.blue === blue).sort((a, b) => b.damage - a.damage)
      box.append(h('div', { class: 'teams', style: { '--augs': Math.max(4, ...table.fighters.map(p => p.augments.filter(id => augments[id]).length)) } }, team(side(me.blue), me, us, most), team(side(!me.blue), me, them, most)))
    } else box.append(h('p', { class: 'game-wait' }, g.score ? '還沒讀到兩隊的資料，開著客戶端就會自己補上。' : settling(g) ? '正在等這一場的對戰紀錄，出來就會自己補上。'
      : '沒讀到這一場的對戰紀錄，開著客戶端時會再試。'))
    return box
  }
  // 點開或收起時，要跟著上下移的那些：排在它後面、而且看得到的
  const below = node => [...list.children].slice([...list.children].indexOf(node) + 1).concat(more).filter(x => { const r = x.getBoundingClientRect(); return r.bottom > 0 && r.top < innerHeight + 700 })
  async function toggle(g) {
    const node = nodes.get(g.id), head = node.firstChild
    if (node.busy) return
    node.busy = true
    try {
      if (!opened.has(g.id)) {
        const box = await inside(g)
        if (nodes.get(g.id) !== node) return   // 等的時候這一列剛好換新的了
        opened.add(g.id)
        head.setAttribute('aria-expanded', 'true')
        node.classList.add('open')
        node.append(box)
        const tall = box.offsetHeight
        node.scrollIntoView({ block: 'nearest', behavior: still() ? 'auto' : 'smooth' })   // 下面放不下就捲上來一點
        play(node, [{ clipPath: `inset(0 0 ${tall}px 0 round 8px)` }, { clipPath: 'inset(0 0 0 0 round 8px)' }], 420)
        for (const x of below(node)) play(x, [{ transform: `translateY(${-tall}px)` }, { transform: 'none' }], 420)
        for (const [i, bit] of [...box.querySelectorAll('.mine > *, .team > *')].entries()) play(bit, [{ opacity: 0, transform: 'translateY(-10px)' }, { opacity: 1, transform: 'none' }], 320, 60 + i * 18)
        for (const [i, bit] of [...box.querySelectorAll('.mine-bar, .mate-dealt i')].entries()) play(bit, [{ transform: 'scaleX(0)' }, { transform: 'none' }], 700, 140 + i * 24)
      } else {
        const box = node.lastChild, tall = box.offsetHeight, moves = []
        opened.delete(g.id)
        head.setAttribute('aria-expanded', 'false')
        node.classList.remove('open')
        if (!still() && !document.hidden) {
          const go = (x, frames) => moves.push(x.animate(frames, { duration: 320, easing: EASE, fill: 'forwards' }))
          go(node, [{ clipPath: 'inset(0 0 0 0 round 8px)' }, { clipPath: `inset(0 0 ${tall}px 0 round 8px)` }])
          go(box, [{ opacity: 1 }, { opacity: 0 }])
          for (const x of below(node)) go(x, [{ transform: 'none' }, { transform: `translateY(${-tall}px)` }])
          await Promise.allSettled(moves.map(m => m.finished))
        }
        box.remove()
        for (const m of moves) m.cancel()
      }
    } finally { node.busy = false }
  }

  // ── 畫 ──
  function draw() {
    const some = pool(), few = some.length < all.length, seen = some.filter(fits), counted = played(some), now = score(counted), average = kda(counted)
    el.classList.toggle('bare', !all.length)
    none.textContent = all.length ? seen.length ? '' : '沒有這樣的場次。' : '打完一場，就會記在這條線上。'
    many.textContent = `近 ${counted.length} 場`
    many.hidden = plenty(); spans.hidden = !plenty()
    spans.lastChild.textContent = `全部 ${played(all).length} 場`
    form.classList.toggle('unknown', !counted.length)
    roll(rate, counted.length ? now.won / counted.length * 100 : 0, v => String(Math.round(v)), 900)
    total.textContent = tell(now)
    mean.textContent = average == null ? '' : `KDA ${average.toFixed(2)}`
    whole.hidden = !(line.hidden = plenty() && !few)
    ;(line.hidden ? whole : line).update(all)
    keep()
    const byHero = games => tally(games, g => champions[g.champion] ? [g.champion] : []), used = byHero(some)
    heroes.update(used.sort((a, b) => b.won + b.lost - a.won - a.lost || b.won - a.won), want.text, small() ? used.length : byHero(all).length)   // 大視窗的「全部」去生涯，那裡是每一場
    const often = Math.max(2, Math.round(counted.length / 40))   // 只選過一次的不排；打得越多，要選過越多次才排進來
    augs.update(tally(some, g => g.augments.filter(id => augments[id])).filter(g => g.won + g.lost >= often).sort((a, b) => lucky(b) - lucky(a) || b.won - a.won), want.text)
    met.textContent = !seen.length || !want.text && !want.result ? '' : want.result ? `${seen.length} 場` : `${seen.length} 場，${tell(score(seen))}`

    const next = [], room = few ? seen.length : shown
    for (const g of seen.slice(0, room)) {
      const day = when(g.at)
      if (!days.has(day)) days.set(day, h('h2', { class: 'games-day' }, day))
      if (!next.includes(days.get(day))) next.push(days.get(day))
      const was = nodes.get(g.id), drawn = JSON.stringify([g, ending(g)])   // 對戰紀錄、流派都可能晚一點才補上
      if (was?.drawn !== drawn) {
        const node = Object.assign(card(g), { drawn }), held = was?.contains(document.activeElement)
        nodes.set(g.id, node)
        if (held) queueMicrotask(() => node.firstChild.focus({ preventScroll: true }))   // 正用鍵盤停在這一列的，換了新的還停在這裡
        if (opened.has(g.id)) {   // 本來就開著的，先留著舊的，拿到新的再換，不會閃一下
          const old = was?.querySelector('.game-more') ?? h('div', { class: 'game-more' })
          append(node, [old])
          node.classList.add('open')
          node.firstChild.setAttribute('aria-expanded', 'true')
          inside(g).then(box => old.isConnected && opened.has(g.id) && old.replaceWith(box))
        }
      }
      next.push(nodes.get(g.id))
    }
    flip(list, () => arrange(list, next))
    more.hidden = !few && seen.length <= shown
    more.textContent = few ? `看更早的 ${all.length - some.length} 場` : `再顯示 ${Math.min(PAGE, seen.length - shown)} 場，還有 ${seen.length - shown} 場`
  }

  function find(id) {
    if (!all.some(g => g.id === id)) return
    if (!pool().some(g => g.id === id)) look('all')   // 比近 20 場更早
    if (!all.some(g => g.id === id && fits(g))) free()   // 篩掉了就先放開
    const at = pool().filter(fits).findIndex(g => g.id === id)
    if (at >= shown) shown = at + PAGE
    draw()
    const node = nodes.get(id)
    node.scrollIntoView({ block: 'center', behavior: 'smooth' })
    const lit = { background: 'color-mix(in srgb, var(--c) 26%, transparent)' }
    play(node.firstChild, [{ background: 'transparent' }, { ...lit, offset: .15 }, { ...lit, offset: .55 }, { background: 'transparent' }], 1700, 280, 'linear')   // 捲到了才亮，停一下再淡掉
  }

  take(first)
  for (const [i, node] of [...list.children].slice(0, 8).entries()) {   // 剛進來：跟在上面那條線後面，一列一列帶出來
    play(node, [{ opacity: 0, transform: 'translateY(20px)' }, { opacity: 1, transform: 'none' }], 460, 260 + i * 50)
    const bar = node.querySelector('.share')
    if (bar) play(bar, [{ clipPath: 'inset(-3px 100% -3px 0)' }, { clipPath: 'inset(-3px 0 -3px 0)' }], 700, 420 + i * 50)
  }
  const off = hear('games', async () => take(await api('games')))
  const entered = moved => {
    untie(el, moved)
    const focus = Number(history.state?.focus)
    if (!focus) return
    history.replaceState({ ...history.state, focus: null }, '')
    find(focus)
  }
  return { el, entered, dispose: off, home: () => cameFrom(el), meet: was => tie(was, el, el.querySelectorAll('.fav .ico[data-h]')) }
}
