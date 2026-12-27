// 成就：一面牆。每一座用打出那個成績的英雄當底，框是白銀、黃金、稜彩，還沒拿到的是暗的。按下去看那一場。
import { decoded, h } from '../core/dom.js'
import { go } from '../core/router.js'
import { play } from '../core/motion.js'
import { when } from '../core/format.js'
import { face } from '../ui/games.js'
import { follow, roleMark, tabs, tie, untie } from '../ui/own.js'
import { book, career, feats } from '../ui/stand.js'
import { tooltip } from '../ui/tooltip.js'

const RANKS = ['silver', 'gold', 'prismatic'], FRONT = ['damage', 'kills', 'streak', 'penta']   // 放大排第一行的四座
export default async function page() {
  const b = await book(), all = feats(b), { list, kinds } = career(b), usual = list[0]?.id
  const killer = [...list].sort((x, y) => slain(y) - slain(x))[0]?.id
  function slain(c) { return c.games.reduce((n, g) => n + (g.score?.kills ?? 0), 0) }

  // 同一位英雄的圖盡量只出現一次：單場最高的一定是那一場，有好幾場可以挑的，挑還沒出現過的
  const met = new Set(all.filter(f => f.game && !f.games).map(f => f.game.champion))
  const pick = f => { const g = f.games?.find(g => !met.has(g.champion)) ?? f.game; if (g) met.add(g.champion); return g }
  const fresh = id => { const other = met.has(id) ? list.find(c => !met.has(c.id))?.id ?? id : id; met.add(other); return other }
  const art = id => id ? h('i', { class: 'trophy-art', style: { 'background-image': `url(/api/splash/${id})` } }) : null
  // 不是哪一場打出來的：用過的英雄排頭像、贏過的類型排圖示，其他的放自己常用的英雄
  const under = {
    pool: () => h('span', { class: 'trophy-faces' }, list.slice(0, 24).map(c => face(b.champions, c.id, 40))),
    kinds: () => h('span', { class: 'trophy-roles' }, kinds.map(k => { const m = roleMark(b.roles, k.role); m.classList.toggle('got', k.won > 0); return m })),
    slain: () => art(fresh(killer)),
  }
  const one = f => {
    const g = pick(f), whole = ['pool', 'kinds', 'slain', 'games'].includes(f.key) && f.value   // 全部加起來的，按了看生涯
    const node = h('button', { class: `trophy ${RANKS[f.level - 1] ?? 'none'}`, type: 'button', disabled: !g && !whole, onClick: () => g ? go('/games', { focus: String(g.id) }) : go('/career', { instead: true }) },
      g ? art(g.champion) : under[f.key]?.() ?? art(fresh(usual)), h('span', { class: 'trophy-say' }, h('span', null, f.name), h('b', { class: 'num' }, f.say(f.value))))
    return tooltip(node, () => [g ? h('strong', null, b.champions[g.champion].name) : null, g ? h('p', { class: 'num' }, when(g.at)) : null, f.level < 3 ? h('p', { class: 'num' }, `下一階 ${f.say(f.steps[f.level])}`) : null].filter(Boolean))
  }
  const front = FRONT.map(key => one(all.find(f => f.key === key))), rest = all.filter(f => !FRONT.includes(f.key)).sort((x, y) => y.level - x.level).map(one)
  const el = h('div', { class: 'page own' }, tabs('/feats'), h('section', { class: 'trophies front' }, front), h('section', { class: 'trophies' }, rest))
  await decoded(...[...met].map(id => `/api/splash/${id}`))
  return {
    el, dispose: follow(b), meet: was => tie(was, el, []),
    entered: moved => {
      untie(el, moved)
      for (const [i, n] of [...front, ...rest].entries()) {
        play(n, [{ opacity: 0, transform: 'translateY(20px)' }, { opacity: 1, transform: 'none' }], 460, 60 + i * 34)
        const pic = n.querySelector('.trophy-art')
        if (pic) play(pic, [{ transform: 'scale(1.3)' }, { transform: 'none' }], 1200, 60 + i * 34)
      }
    },
  }
}
