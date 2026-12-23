// 拿到英雄之後要做的事：帶什麼、先點什麼、怎麼出裝、找哪些海克斯。平常的挑法和英雄頁、寫進商店的那一份一樣；
// 手上有海克斯、身上有裝備之後，出裝和海克斯都用主程式照現在的搭配重算過的。
import { h, img } from '../core/dom.js'
import { RATINGS } from '../core/features.js'
import { avg, res, state, stats } from '../core/data.js'
import { link } from '../core/router.js'
import { flip, morph, roll } from '../core/motion.js'
import { profiles, route, styles } from '../ui/build.js'
import { niceDomain } from '../ui/ranktable.js'
import { RARITY, segmented, tier } from '../ui/controls.js'
import { tooltip } from '../ui/tooltip.js'
import { augFace, itemIcon, reliable, skillOrder, spellPair } from '../ui/things.js'
import { delta, pct } from '../core/format.js'

const LISTED = RATINGS ? 5 : 8, SLOTS = 6, WAYS = 3
let uid = 0
const settled = async jobs => (await Promise.allSettled(jobs)).map(r => (r.status === 'fulfilled' ? r.value : null))
const differ = (a, b) => JSON.stringify(a) !== JSON.stringify(b)
const core = build => [...(build?.core ?? [])].sort()

// 對面打出來的傷害：左邊物理、右邊魔法，中間那條照比例分。圖示是遊戲自己的物攻和魔攻
function facing(sign) {
  const left = h('b', { class: 'num' }), right = h('b', { class: 'num' }), icon = kind => sign(kind) && img(sign(kind), 18)
  const el = tooltip(h('div', { class: 'foes', role: 'img', hidden: true }, h('span', null, '對面'), icon('scalead'), left, h('i'), right, icon('scaleap')),
    () => [h('strong', null, '對面的傷害'), h('p', null, '照這五位英雄平常打的量估的。大多是同一種時，防禦裝會換成擋得住的，勝率不變。')])
  el.update = foes => {
    el.hidden = !foes
    if (!foes) return
    const ad = Math.round(foes.physical * 100)
    el.style.setProperty('--p', `${ad}%`)
    el.className = `foes${ad >= 65 ? ' ad' : ad <= 35 ? ' ap' : ''}`
    el.setAttribute('aria-label', `對面的傷害：物理 ${ad}%，魔法 ${100 - ad}%`)
    roll(left, ad, v => `${Math.round(v)}%`)
    roll(right, 100 - ad, v => `${Math.round(v)}%`)
  }
  return el
}

export function plan({ items, augments }) {
  const kit = h('section', { class: 'kit', id: 'kit', hidden: true }), hexes = h('section', { class: 'hexes', id: 'hexes', hidden: true })
  const list = h('div', { class: 'hex-list' }), heads = h('div', { class: 'hex-cols', 'aria-hidden': 'true' }), note = h('p', { class: 'kit-note', hidden: true }), rows = new Map()
  let shown = 0, turn = 0, best = null, rarity = 'prismatic', build = null, ways = null, offers = null, suited = null, board = null, foes = null
  // 遊戲裡各種數值的圖示，從裝備的說明裡找，換版本時檔名會變
  const signs = new Map(Object.values(items).flatMap(i => i.tooltip?.blocks ?? []).flatMap(b => b.spans ?? []).filter(s => s.asset).map(s => [s.asset.split('/').pop().split('-')[0], s.asset]))
  const foe = facing(kind => signs.get(kind))

  // 同一張海克斯留著同一個節點，重排時才滑得過去
  function row({ id, name, gain, tier: grade, best, styles = [] }, domain, cols) {
    let n = rows.get(id)
    if (!n) {
      n = { tier: h('span'), dev: h('span', { 'aria-hidden': 'true' }, h('i', { class: 'stem' }), h('i', { class: 'pt' }, h('b'))), num: h('b', { class: 'num' }) }
      n.el = link(h('a', null, augFace(augments, id, 32), h('span', { class: 'hex-name' }, augments[id]?.name ?? name), n.tier, n.dev, n.num), `/augments/${id}`)
      rows.set(id, n)
    }
    const now = grade ? tier(grade) : h('span')
    n.tier.replaceWith(now)
    n.tier = now
    // 選了這張，走每一派各會贏多少。亮的是這張最適合的那一派，差不多的一起亮
    for (const old of n.el.querySelectorAll('.by')) old.remove()
    n.tier.after(...cols.map(({ key, word, more }) => {
      const { rate, fits } = styles.find(s => s.key === key) ?? {}
      return h('span', { class: `by num${fits ? ' on' : ''}${more ? ' more' : ''}`, 'aria-label': rate == null ? null : `走${word}勝率 ${pct(rate)}%${fits ? '，這張適合這一派' : ''}` }, rate == null ? '' : pct(rate))
    }))
    n.el.className = `hex${best ? ' best' : ''}`
    n.dev.className = `dev${gain < 0 ? ' down' : ''}`
    n.dev.style.setProperty('--v', Math.max(-1, Math.min(1, gain / domain)).toFixed(3))
    roll(n.num, gain, delta)
    return n.el
  }
  function drawHexes(moving) {
    // 三選一的面板開著時，先講眼前這三張
    const facing = offers?.length ? offers.filter(o => o.gain != null) : null
    const all = facing ?? (suited ?? best?.filter(a => !a.general) ?? []).filter(a => augments[a.id])
    const some = facing ?? all.filter(a => augments[a.id].rarity === rarity).slice(0, LISTED), domain = niceDomain(all.map(a => a.gain))
    const cols = board?.cols().filter(c => all.some(a => a.styles?.some(s => s.key === c.key))) ?? []
    heads.replaceChildren(...cols.map(c => h('span', { class: c.more ? 'more' : null }, c.word)))
    heads.hidden = !cols.length
    hexes.style.setProperty('--n', cols.length)
    hexes.style.setProperty('--few', cols.filter(c => !c.more).length)
    hexes.classList.toggle('by-way', !!cols.length)
    const change = () => list.replaceChildren(...some.map(a => row(a, domain, cols)))
    moving ? flip(list, change) : change()
    hexes.hidden = !all.length
  }
  const kinds = segmented({ label: '稀有度', compact: true, value: rarity, options: Object.entries(RARITY).reverse().map(([k, v]) => ({ value: k, label: v, dot: k })), onChange: v => { rarity = v; drawHexes() } })
  hexes.append(h('header', null, h('h2', null, '海克斯'), kinds), heads, list)

  // 一派一排。該出的那一派在最上面、攤開整套；別派照勝率往下排、只放核心，點一下換它攤開
  function drawWays(d) {
    // 主程式還沒算好的時候照平常的來，和寫進商店的一樣
    const usual = styles(d.builds).map(s => {
      const p = profiles(s)[0], r = route(p, items)
      return { key: s.key, rate: p.winRate, core: r.order, items: [...r.order, r.boots?.item.id, ...r.later.map(l => l.item.id)].filter(Boolean).slice(0, SLOTS), bought: [], next: null }
    })
    const el = h('div', { class: 'lanes', role: 'radiogroup', 'aria-label': '流派' }), lines = new Map(), name = `way${++uid}`
    const all = () => ways ?? usual, lead = () => (all().find(w => w.key === build?.key) ?? all()[0])?.key
    const word = w => w.name ?? d.names?.[w.key]?.name ?? w.key, seen = []
    let open = null   // 使用者自己點開的那一派；null 是跟著該出的
    function some() {
      const first = lead(), sorted = [...all()].sort((a, b) => (b.key === first) - (a.key === first) || b.rate - a.rate), top = sorted.slice(0, WAYS)
      if (!sorted.some(w => w.key === open)) open = null
      else if (!top.some(w => w.key === open)) top[WAYS - 1] = sorted.find(w => w.key === open)
      for (const w of top) if (!seen.includes(w.key)) seen.push(w.key)
      return top
    }
    function line(w, on) {
      let n = lines.get(w.key)
      if (!n) {
        n = { input: h('input', { type: 'radio', name, value: w.key }), rate: h('span', { class: 'num' }), pack: h('div', { class: 'kit-way' }), icons: new Map() }
        n.el = h('div', null, h('label', null, n.input, h('b', null, word(w)), h('span', { class: 'lane-rate' }, n.rate, h('small', null, '%'))), n.pack)
        n.input.addEventListener('change', () => { open = w.key === lead() ? null : w.key; draw() })
        lines.set(w.key, n)
      }
      n.input.checked = on
      roll(n.rate, w.rate, v => pct(v))
      morph(n.pack, () => { n.el.className = `lane${on ? ' wide' : ''}${w.key === lead() ? ' now' : ''}`; fill(n, w, on) })
      return n.el
    }
    // 核心和鞋子大，後面的小，一共六格。同一件留著同一張圖，換大小、換位置都滑過去
    function fill(n, w, on) {
      const shoes = id => items[id]?.categories.includes('Boots'), big = on ? w.items.filter(id => w.core.includes(id) || shoes(id)) : w.core, small = on ? w.items.filter(id => !big.includes(id)) : []
      const old = n.icons
      n.icons = new Map()
      const icon = (id, late) => {
        const el = old.get(id) ?? itemIcon(items, id, 38), got = w.bought.includes(id), next = id === w.next && w.key === lead()
        el.classList.toggle('late', late)
        el.classList.toggle('got', got)
        el.classList.toggle('next', next)
        // 因為對面才換上的，角落放它擋的那一種防禦
        const guard = w.guards?.includes(id) && foes, badge = guard && signs.get(foes.physical > .5 ? 'scalearmor' : 'scalemr')
        el.querySelector('.guard')?.remove()
        if (badge) el.append(h('i', { class: 'guard' }, img(badge, 14)))
        if (items[id]) el.setAttribute('aria-label', `${items[id].name}${got ? '，已經買了' : next ? '，下一件' : ''}${guard ? `，因為對面${foes.physical > .5 ? '物理' : '魔法'}多才換的` : ''}`)
        n.icons.set(id, el)
        return el
      }
      n.pack.replaceChildren(...big.map(id => icon(id, false)), ...(small.length ? [h('i', { class: 'kit-gap' })] : []), ...small.map(id => icon(id, true)))
    }
    function draw() {
      const now = some(), at = open ?? lead(), change = () => el.replaceChildren(...now.map(w => line(w, w.key === at)))
      el.firstChild ? flip(el, change) : change()
    }
    draw()
    // 該先買的那幾件真的變了才收回去看該出的，只換了先後不算，使用者自己點去看別派時不拉回來
    // 海克斯清單的欄位照第一次出現的先後，該出的換了人也不會整欄對調
    return { el, cols: () => some().map((w, i) => ({ key: w.key, word: word(w), more: i > 1 })).sort((a, b) => seen.indexOf(a.key) - seen.indexOf(b.key)), update(moved) { if (moved) open = null; draw() } }
  }
  function drawKit(d, spells, skills) {
    const skill = reliable(d.skills), spell = reliable(d.summoners)
    board = drawWays(d)
    kit.replaceChildren(...[
      h('header', null, h('h2', null, '出裝'), foe),
      h('div', { class: 'kit-quick' }, spell && spellPair(spells, spell.spells, 30), skill && skills && skillOrder(skills, skill.order, 30)), board.el, note].filter(Boolean))
  }

  async function load(id) {
    const mine = ++turn
    kit.hidden = hexes.hidden = true
    best = board = null
    rows.clear()
    if (!id) return
    const [d, mixed, spells, skills, names] = await settled([stats(`champion-details/${id}`), avg(`champion/${id}`), res('summoner-spells'), res('champion-skills'), res('archetypes')])
    if (mine !== turn) return
    if (d && spells) { d.names = names; drawKit(d, spells, skills?.[id]); kit.hidden = false }
    best = mixed?.augments.all ?? null
    drawHexes()
  }
  return {
    kit, hexes,
    update(id, live) {
      const key = `${id}|${state.bracket}|${state.info.version}`, old = { build, ways, offers, suited, foes }
      build = live.build ?? null
      ways = live.ways?.length ? live.ways : null
      offers = live.augments?.offers ?? null
      suited = live.suited ?? null
      foes = live.foes ?? null
      foe.update(foes)
      note.textContent = build?.problem ?? ''   // 出裝放不進商店才說，沒事就不說
      note.hidden = !note.textContent
      kinds.hidden = !!offers?.length
      if (key !== shown) { shown = key; load(id); return }
      if (differ([build, ways, foes], [old.build, old.ways, old.foes])) board?.update(differ(core(build), core(old.build)))
      if (differ([build?.key, ways, offers, suited], [old.build?.key, old.ways, old.offers, old.suited])) drawHexes(true)
    },
  }
}
