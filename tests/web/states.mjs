// 對局頁從開程式到打完的每一種樣子。狀態都從主程式的範例變出來，欄位才不會和真的不一樣。
import assert from 'node:assert/strict'
import { read, view, js, push, wait } from './edge.mjs'

const [game, bench, cards, overview, average] = await Promise.all(['live', 'live_bench', 'live_cards', 'rating_overview', 'avg_champion_157'].map(n => read(`ui/${n}.json`)))
const { versions: [{ dataPath }] } = await read('aramkit/versions.json')
const details = await read('aramkit/high-champion-details-157.json')
const edit = (state, change) => { const s = structuredClone(state); change(s); return s }
export const mine = s => s.teams[0].players.find(p => p.me)

const quiet = { phase: 'idle', supported: null, mapId: null, teams: [], cards: [], bench: [], build: null, augments: null, ways: null, suited: null, trust: 'trial', gameVersion: '16.24' }
const playing = { ...game, augments: null }
// 手上的和候補席最好的那位交換
const swapped = edit(bench, s => {
  const me = mine(s), best = s.bench.find(c => c.best)
  s.bench = s.bench.map(c => (c === best ? me.champion : c))
  Object.assign(me, { championId: best.id, champion: best })
})
// 隊友都選定了：最配的那位勝率比手上的還低，隊友也有一位換掉比較好
const LOWER = 69, OTHER = 10
const suits = edit(bench, s => {
  s.lacks = ['magic', 'wave_clear']
  mine(s).champion.winRate = .5
  s.bench.forEach(c => { c.best = c.fits = c.id === LOWER })
  s.teams[0].players[1].swap = { ...s.bench.find(c => c.id === OTHER) }
  s.teams[0].players[2].champion.fits = true   // 這位不必換
})
// 手上這位就是最配的
const settled = edit(suits, s => {
  s.bench.forEach(c => { c.best = c.fits = false })
  mine(s).champion.best = mine(s).champion.fits = true
})
const drawn = edit(cards, s => {
  s.lacks = ['frontline']
  s.cards.forEach((c, i) => { c.best = c.fits = i === 2 })
})
// 對面幾乎都打魔法：鞋子和最後一件換成擋魔法的
const against = (state, physical, swaps) => edit(state, s => {
  const change = list => list.map(id => swaps[id] ?? id), guards = Object.values(swaps)
  s.foes = { physical, guards, icons: guards.map(id => `assets/item/${id}.webp`) }
  Object.assign(s.build, { items: change(s.build.items), bought: [] })
  s.ways.forEach((w, i) => Object.assign(w, { bought: [] }, i ? {} : { items: change(w.items), guards }))
})
// 還沒進遊戲：手上和身上都是空的
const fresh = { ...playing, phase: 'loading', suited: null, build: { ...game.build, bought: [], next: null }, ways: game.ways.map(w => ({ ...w, bought: [], next: null })) }
const noScore = state => p => Object.assign(p, { rating: null, ratingState: p.hidden ? 'hidden' : state })

const BLOCKS = { 標題: '.live-head', 英雄: '#lead', 卡片: '.deal', 候補席: '#bench', 出裝: '#kit', 海克斯: '#hexes', 隊友: '#mates', 兩隊: '#crowd, .duel-box', 我的分數: '#rest', 最強: '#tops', 最近: '#recent' }
const RESTING = ['標題', '我的分數', '最強', '最近'], DEALT = ['卡片', '兩隊'], PICKED = ['英雄', '候補席', '出裝', '海克斯', '兩隊'], PLAYING = ['英雄', '出裝', '海克斯', '兩隊']
/** blocks 是這時候看得到的區塊，沒寫到的就不該出現 */
export const STATES = {
  離線: { state: { ...quiet, phase: 'offline', gameVersion: null }, blocks: RESTING, title: '等你打開遊戲' },
  待機: { state: quiet, blocks: RESTING, title: '等你開局' },
  兩張卡: { state: { ...cards, cards: cards.cards.slice(0, 2) }, blocks: DEALT, cards: 2, people: 5 },
  三張卡: { state: cards, blocks: DEALT, cards: 3, people: 5 },
  候補席: { state: bench, blocks: PICKED, seats: 8, people: 5 },
  換成最好: { state: swapped, blocks: PICKED, seats: 8, people: 5 },
  載入: { state: fresh, blocks: PLAYING, people: 10 },
  對局: { state: playing, blocks: PLAYING, people: 10 },
  選海克斯: { state: game, blocks: PLAYING, people: 10 },
  結束: { state: { ...playing, phase: 'ended' }, blocks: ['標題', '兩隊', '我的分數', '最近'], title: '贏了', people: 10 },
}
/** 比較少見，但一樣不可以擠破 */
export const RARE = {
  大廳: { state: { ...quiet, phase: 'lobby', supported: true }, blocks: RESTING, title: '在房間裡' },
  配對中: { state: { ...quiet, phase: 'queue', supported: true }, blocks: RESTING, title: '配對中' },
  找到對局: { state: { ...quiet, phase: 'ready', supported: true }, blocks: RESTING, title: '找到對局了' },
  不是大混戰: { state: { ...quiet, phase: 'game', supported: false }, blocks: ['標題'], title: '這場不是大混戰' },
  遊戲比較新: { state: { ...quiet, gameVersion: '16.25' }, blocks: RESTING, title: '等你開局' },
  長名字的卡片: { state: { ...cards, cards: [{ ...cards.cards[0], id: 888, name: '睿娜妲．格萊斯克' }, { ...cards.cards[1], id: 20, name: '努努和威朗普' }, { id: 99999, name: null, tier: null, winRate: null, rank: null, best: false }] }, blocks: DEALT, cards: 3, people: 5 },
  候補席坐滿: { state: edit(bench, s => { for (const id of [1, 2, 3]) s.bench.push({ id, name: null, tier: `T${id}`, winRate: .55 - id / 100, rank: 10 + id, best: false }) }), blocks: PICKED, seats: 11, people: 5 },
  長名字又寫不進商店: { state: edit(playing, s => { mine(s).championId = 888; s.build = { ...s.build, written: false, problem: '寫入出裝時出錯，這場沒有放進商店', key: null, core: [], icons: [], items: [], bought: [], next: null } }), blocks: PLAYING, people: 10 },
  分數還在算: { state: edit(fresh, s => s.teams.forEach(t => { t.rating = null; t.players.forEach(noScore('loading')) })), blocks: PLAYING, people: 10 },
  卡片裡有最配的: { state: drawn, blocks: DEALT, cards: 3, people: 5 },
  候補席有最配的: { state: suits, blocks: PICKED, seats: 8, people: 5 },
  手上就最配: { state: settled, blocks: PICKED, seats: 8, people: 5 },
  對面打魔法: { state: against(playing, .17, { 3008: 3111, 3036: 3156 }), blocks: PLAYING, people: 10 },
  對面打物理: { state: against(playing, .834, { 3008: 3047, 3036: 3143 }), blocks: PLAYING, people: 10 },
  隊友檢驗沒過: { state: edit({ ...cards, trust: 'failed' }, s => s.teams.forEach(t => { t.rating = null; t.players.forEach(noScore('off')) })), blocks: DEALT, cards: 3, people: 5 },
  兩隊檢驗沒過: { state: edit({ ...playing, trust: 'failed' }, s => s.teams.forEach(t => { t.rating = null; t.players.forEach(noScore('off')) })), blocks: PLAYING, people: 10 },
}

/** 我的隱藏分：最後一場是用哪位英雄打的、贏了沒、幾分鐘前開始、加減幾分 */
export const scores = ({ championId = mine(game).championId, win = true, ago = 20, gap = win ? 38 : -38 } = {}) => edit(overview, o => {
  const last = Object.assign(o.me.history.at(-1), { championId, win, at: Date.now() - ago * 60e3 })
  o.me.history.at(-2).score = last.score - gap
})
/** 範例只有 157 的整頁資料，別的英雄借它的來看版面 */
export function ready() {
  view.give = { 'rating/overview': scores() }
  for (const id of [mine(game).championId, 888]) Object.assign(view.give, { [`ak/${dataPath}/stats/all/champion-details/${id}.json`]: details, [`avg/champion/${id}`]: average })
}
export const seen = () => js(`Object.entries(${JSON.stringify(BLOCKS)}).filter(([, s]) => [...document.querySelectorAll(s)].some(e => e.checkVisibility() && e.getBoundingClientRect().height > 1)).map(([name]) => name)`)
/** 這個狀態該看到什麼。上面兩張表寫的是隱藏分開著的樣子；關著時沒有十人表和分數，選角時改放四位隊友 */
export function want(name) {
  const it = STATES[name] ?? RARE[name], { phase } = it.state
  if (view.ratings) return it
  const blocks = phase === 'ended' ? ['標題', '最強', '最近'] : it.blocks.filter(b => b !== '我的分數').map(b => (b !== '兩隊' ? b : phase === 'select' ? '隊友' : null)).filter(Boolean)
  return { ...it, blocks, people: phase === 'select' ? 4 : 0, title: phase === 'ended' ? '打完了' : it.title }
}
/** 換成某個狀態，等到該出現的都出現、不該出現的都收起來 */
export async function show(name) {
  const { state } = STATES[name] ?? RARE[name], { blocks } = want(name)
  await push(state)
  for (let i = 0; i < 60 && String(await seen()) !== String(blocks); i++) await wait(50)
  assert.deepEqual(await seen(), blocks, `「${name}」看得到的區塊`)
}
