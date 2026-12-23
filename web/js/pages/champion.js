import { h, img } from '../core/dom.js'
import { avg, extra, res, whenNewer } from '../core/data.js'
import { back, backLabel } from '../core/router.js'
import { pct, delta, int, clock } from '../core/format.js'
import { play } from '../core/motion.js'
import { rankTable } from '../ui/ranktable.js'
import { segmented, field, section, champTier, rarityOptions, stageOptions, slotOptions } from '../ui/controls.js'
import { augName, itemName, itemIcon, col, reliable, combos, skillOrder, spellPair, twCredit } from '../ui/things.js'
import { profiles, route, styles } from '../ui/build.js'
import { fact } from '../ui/detail.js'
import { china, guessed, siteCols, withKit } from '../ui/sites.js'

const MOD = { damageDealt: '造成傷害', damageTaken: '承受傷害', abilityHaste: '技能加速', tenacity: '韌性', healing: '治療量', attackSpeed: '攻擊速度', shielding: '護盾量', energyRegen: '能量回復' }
const modText = m => `${m.value > 0 ? '+' : '−'}${m.unit === 'percent' ? `${+(Math.abs(m.value) * 100).toFixed(1)}%` : Math.abs(m.value)}`
const one = v => v.toFixed(1)
const PERF = [
  ['對英雄傷害', 'damageToChampions', int], ['承受傷害', 'damageTaken', int], ['減傷', 'damageSelfMitigated', int], ['對防禦塔傷害', 'damageDealtToTurrets', int],
  ['治療隊友', 'healsOnTeammates', int], ['給隊友護盾', 'damageShieldedOnTeammates', int], ['控場秒數', 'timeCcingOthers', one], ['賺到的錢', 'goldEarned', int],
  ['擊殺', 'kills', one], ['死亡', 'deaths', one], ['助攻', 'assists', one], ['參團率', 'killParticipation', v => `${pct(v, 0)}%`],
  ['傷害占比', 'damageShare', v => `${pct(v, 0)}%`], ['每塊錢打出的傷害', 'damageGoldEfficiency', v => v.toFixed(2)], ['多殺次數', 'multikills', one], ['吃兵', 'cs', int]]

// ARAMKit 的這位英雄拿不到時用的：每一項都是空的
const NOTHING = { champion: { stats: {} }, augments: { all: [], stages: {} }, augmentCombinations: [], skills: [], summoners: [], builds: { filtered: { archetypes: [] } }, items: { filtered: { all: [] } } }

export default async function champion({ id }) {
  const optional = file => res(file).catch(() => null)
  const [champions, augments, items, spells, skills, archetypes, usual] = await Promise.all([
    res('champions'), res('augments'), optional('items'), optional('summoner-spells'), optional('champion-skills'), optional('archetypes'), extra('champion-performance-averages')])
  const me = champions[id]
  if (!me) throw new Error('這個版本沒有這位英雄')
  const [found, mixed, all] = await Promise.all([extra(`champion-details/${id}`), avg(`champion/${id}`), avg('champions')])
  const full = !!(found && items && spells && skills && archetypes), d = full ? found : NOTHING
  const { aramkit, aramhex, arammeta } = mixed.sites, place = all.champions.find(c => c.id === mixed.id)
  const s = d.champion.stats, base = mixed.winRate, average = usual?.averages ?? {}, mySkills = skills?.[id]
  // 勝率和海克斯是幾站的平均；出裝、裝備、技能只有 ARAMKit 有，要和它自己的勝率比
  const kit = s.winRate, line = { value: kit, label: '這位英雄' }, gainCols = [col.gain(() => kit), col.win, col.pick]

  const order = o => skillOrder(mySkills, o, 30), pair = list => spellPair(spells, list, 30)

  // ── 開頭 ──
  const portrait = img(me.icon, 76)
  portrait.style.viewTransitionName = 'portrait'
  portrait.loading = 'eager'
  const mods = me.balance?.modifiers || [], tweaks = me.balance?.abilityChanges || []
  const hero = h('header', { class: 'hero' },
    h('div', { class: 'splash', 'aria-hidden': 'true', style: { 'background-image': `url(/api/splash/${id})` } }),
    h('button', { class: 'btn quiet back', type: 'button', onClick: back }, backLabel()),
    h('div', { class: 'who' }, portrait, h('div', null, h('h1', null, me.name), h('p', null, me.title))),
    h('div', { class: 'facts' },
      h('div', { class: 'fact main' }, h('span', null, '勝率'), h('b', { class: 'num' }, pct(base)), place?.tier ? champTier(place.tier) : null),
      (aramkit || aramhex) && (aramkit ? aramhex || arammeta : arammeta) ? fact('國服', pct(china(mixed))) : null,
      arammeta ? fact('台服', pct(arammeta.winRate), twCredit(`champion/${id}`)) : null,
      full ? [fact('選取率', pct(s.pickRate)), fact('藍方', pct(s.blueWinRate)), fact('紅方', pct(s.redWinRate)), fact('平均時長', clock(s.gameDuration))] : null),
    mods.length || tweaks.length ? h('div', { class: 'balance' },
      mods.length ? h('p', null, h('span', { class: 'mod' }, '這個模式的調整'), mods.map(m => h('span', { class: 'mod' }, MOD[m.key] || m.key, ' ', h('b', { class: 'num' }, modText(m))))) : null,
      tweaks.length ? h('details', null, h('summary', null, `技能也改了 ${tweaks.length} 個`), tweaks.map(c => h('p', null, h('b', null, `${c.key} ${c.ability}`), c.lines.join(' ')))) : null) : null)

  // ── 出裝路線 ──
  let clean = true, arch = 0, picked = 0, way = 0, archSeg
  const path = h('div', { class: 'path' }), ways = h('div', { class: 'ways' })
  // 推的那一派排最前面，和對局頁、寫進商店的一樣；沒推的照來源的順序接在後面
  const lead = styles(d.builds).map(a => a.key), turn = a => lead.includes(a.key) ? lead.indexOf(a.key) : lead.length
  const source = () => [...(clean ? d.builds.filtered : d.builds.unfiltered).archetypes].sort((a, b) => turn(a) - turn(b))
  const list = () => profiles(source()[arch])
  const buildTable = rankTable({
    label: '核心三件', sortKey: null, limit: 5, keyOf: r => r.itemSet.map(i => i.id).join(), baseline: line, columns: gainCols, empty: '這個流派的樣本太少。',
    name: r => ({
      tag: 'button', attrs: { type: 'button' }, kids: h('span', { class: 'trio' }, r.itemSet.map(i => img(items[i.id]?.icon, 30, items[i.id]?.name))),
      setup: el => el.addEventListener('click', () => { picked = list().findIndex(p => p.itemSet.map(i => i.id).join() === r.itemSet.map(i => i.id).join()); way = 0; drawPath(true) }),
    }),
  })
  function drawPath(animate) {
    const p = list()[picked]
    ways.replaceChildren()
    if (!p) return path.replaceChildren(h('p', { class: 'note' }, '這個流派的樣本太少，沒有完整路線。'))
    const { start, boots, later, order: seq } = route(p, items, way)
    const stop = (label, kids, sub) => h('div', { class: 'stop' }, h('span', { class: 'stop-label' }, label), h('div', { class: 'stop-items' }, kids), sub ? h('small', { class: 'num' }, sub) : null)
    path.replaceChildren(...[
      start && stop('出門', start.items.map(i => itemIcon(items, i.id, 30))),
      ...seq.map((iid, n) => stop(`第 ${n + 1} 件`, itemIcon(items, iid, 44), items[iid]?.name)),
      boots && stop('鞋子', itemIcon(items, boots.item.id, 36), boots.item.id ? items[boots.item.id]?.name : '不買鞋'),
      later.length ? stop('之後看情況', later.map(l => itemIcon(items, l.item.id, 30))) : null].filter(Boolean))
    if (p.routes.length > 1) ways.append(h('span', null, '買的順序'), segmented({
      label: '買的順序', compact: true, value: way, onChange: v => { way = v; drawPath(true) },
      options: p.routes.slice(0, 4).map((x, i) => ({ value: i, label: `${x.purchaseOrder.slice(0, 2).map(o => items[o.id]?.name).join('→')} ${pct(x.winRate)}%` })),
    }))
    if (animate) [...path.children].forEach((n, i) => play(n, [{ opacity: 0, transform: 'translateX(-14px)' }, { opacity: 1, transform: 'none' }], 420, i * 36))
    buildTable.querySelectorAll('.rt-row').forEach((n, i) => n.setAttribute('aria-pressed', String(i === picked)))
  }
  function drawBuild(animate) {
    archSeg?.remove()
    archSeg = segmented({ label: '流派', value: arch, options: source().map((a, i) => ({ value: i, label: `${archetypes[a.key]?.name ?? a.key} ${pct(a.winRate, 0)}%` })), onChange: v => { arch = v; picked = way = 0; drawBuild(true) } })
    buildBar.prepend(archSeg)
    buildTable.update(list())
    drawPath(animate)
  }
  const cleanSwitch = onChange => segmented({ label: '統計口徑', compact: true, value: 'clean', options: [{ value: 'clean', label: '一般情況' }, { value: 'raw', label: '含海克斯聯動' }], onChange })
  const buildBar = h('div', { class: 'bar' }, h('span', { class: 'grow' }), cleanSwitch(v => { clean = v === 'clean'; arch = picked = way = 0; drawBuild(true) }))

  const skill = reliable(d.skills), spell = reliable(d.summoners)
  const quick = h('div', { class: 'quick' },
    skill ? h('div', null, h('span', null, '先點滿'), order(skill.order)) : null,
    spell ? h('div', null, h('span', null, '帶'), pair(spell.spells)) : null)
  const short = (label, kids, list) => {
    const t = rankTable({ label, ranked: false, sortKey: null, limit: 5, keyOf: r => r.rank, baseline: line, name: r => ({ kids: kids(r) }), columns: gainCols })
    t.update(list)
    return t
  }

  // ── 海克斯 ──
  let stage = 'all', rarity = '', query = ''
  const lists = { all: withKit(mixed.augments.all, d.augments.all) }
  for (const n in mixed.augments.stages) lists[n] = withKit(mixed.augments.stages[n], d.augments.stages[n])
  const augTable = rankTable({ label: '海克斯', sortKey: null, limit: 14, keyOf: r => r.id, baseline: { value: base, label: '這位英雄' }, winRate: r => base + r.gain,
    name: r => augName(augments, r.id, { t: r.tier, sub: r.general ? '這位英雄太少人拿，用全部英雄估的' : guessed(r) ? '這一次太少人拿，用不分次的估的' : null }), empty: '沒有符合條件的海克斯。',
    columns: [{ ...gainCols[0], value: r => r.gain }, ...siteCols(lists.all, 'gain', v => delta(v)), ...(full ? [col.pick] : [])] })
  // 估出來的平常不列，要找那一個才看得到
  const drawAug = () => augTable.update(lists[stage].filter(r => augments[r.id] && (query ? augments[r.id].name.includes(query) : !guessed(r)) && (!rarity || augments[r.id].rarity === rarity)))
  const augBar = h('div', { class: 'bar' },
    segmented({ label: '稀有度', value: '', options: rarityOptions(), onChange: v => { rarity = v; drawAug() } }),
    segmented({ label: '第幾次選', value: 'all', options: stageOptions(), onChange: v => { stage = v; drawAug() } }),
    h('span', { class: 'grow' }), field({ label: '找海克斯', placeholder: '找海克斯', onInput: v => { query = v; drawAug() } }))

  // ── 單件裝備 ──
  let slot = 'all', pure = true
  const itemTable = rankTable({ label: '裝備', sortKey: null, limit: 10, keyOf: r => r.id, baseline: line, name: r => itemName(items, r.id), columns: gainCols })
  const drawItems = () => { const src = pure ? d.items.filtered : d.items.unfiltered; itemTable.update((slot === 'all' ? src.all : src.slots[slot]).filter(r => items[r.id])) }
  const itemBar = h('div', { class: 'bar' },
    segmented({ label: '第幾件', value: 'all', options: slotOptions(), onChange: v => { slot = v; drawItems() } }),
    h('span', { class: 'grow' }), cleanSwitch(v => { pure = v === 'clean'; drawItems() }))

  // ── 表現：跟全部英雄的平均比 ──
  const perf = h('div', { class: 'perf' }, PERF.filter(([, k]) => s[k] != null && average[k]).map(([label, k, f]) => {
    const r = s[k] / average[k] - 1
    return h('div', { class: 'perf-row' }, h('span', null, label),
      h('div', { class: `dev plain${Math.abs(r) > 1 ? ' over' : ''}${r < 0 ? ' down' : ''}`, 'aria-hidden': 'true', style: { '--v': Math.max(-1, Math.min(1, r)).toFixed(3) } }, h('i', { class: 'mid' }), h('i', { class: 'stem' }), h('i', { class: 'pt' }, h('b'))),
      h('b', { class: 'num' }, f(s[k])), h('small', { class: 'num' }, `${delta(r, 0)}%`))
  }))
  const kinds = [['物理', s.physicalDamageToChampions], ['魔法', s.magicDamageToChampions], ['真實', s.trueDamageToChampions]]
  const sum = kinds.reduce((a, k) => a + k[1], 0) || 1
  const blend = h('div', { class: 'blend' },
    h('div', { class: 'blend-bar', 'aria-hidden': 'true' }, kinds.map(([, v]) => h('i', { style: { flex: String(v / sum) } }))),
    h('p', null, kinds.map(([k, v]) => h('span', null, `${k}傷害 `, h('b', { class: 'num' }, `${pct(v / sum, 0)}%`)))))

  const el = h('div', { class: 'page champion' }, hero,
    full ? section('build', '這樣出', null, quick, path, ways, buildBar, buildTable) : section('build', '這樣出', null, h('p', { class: 'note' }, '出裝和技能的資料現在拿不到，晚點再打開看看。')),
    section('augments', '這樣拿海克斯', arammeta ? twCredit(`champion/${id}`) : null, augBar, augTable),
    d.augmentCombinations.length ? section('combos', '湊在一起更強', null, combos(d.augmentCombinations.slice(0, 10), augments, kit)) : null,
    ...(full ? [section('items', '單件裝備', null, itemBar, itemTable),
    section('perf', '和全部英雄的平均比', null, blend, perf),
    section('skills', '其他點法', null, short('技能先後', r => order(r.order), d.skills)),
    section('spells', '其他召喚師技能', null, short('召喚師技能', r => pair(r.spells), d.summoners))] : []))
  drawBuild(false); drawAug(); drawItems()
  whenNewer(el, mixed, all)
  return { el, title: me.name }
}
