// 和大家比：一位英雄的每一項贏過幾成的場次，還有生涯和成就要的數字。只算，不畫。
//
// 「贏過幾 %」怎麼來：這一場的每一項是大家玩這位英雄時的幾倍，再看同一位英雄的場次平常會差多少，換成排在第幾。
// 大家的平均是主程式從 ARAMKit 拿的（/api/norms）；「平常會差多少」是用自己打過的場次量的，所以整個是推估，打得越少越不準。
// 只和同一位英雄比，每種職業看重的不一樣（CARE）：法師和射手看傷害、看能不能活著，坦克看扛了多少，輔助看參團。
// 後面這兩點參考 AramMeta 公開的研究（github.com/Lanternko/arammeta）。
import { api, res } from '../core/data.js'
import { int, pct } from '../core/format.js'
import { kda, played, score } from './games.js'

const ROLES = ['Tank', 'Fighter', 'Assassin', 'Mage', 'Marksman', 'Support']
const whole = v => `${pct(v, 0)}%`

/* of：這一場打出多少；usual：大家平均多少。
   時間：打得越久數字越大的要換成一分鐘來比。each 連寫出來的也是一分鐘多少（承傷、控場），rate 只有比的時候換（陣亡）
   mid：一半的場次是平均的幾倍；wide：同一位英雄每一場平常差多少；slope：打得越久會多幾成；less：越少越好；pad：接近 0 的不要變成無限多倍
   這幾個數字是 2026-12-27 從 40 場、每場十個人量出來的，只看數字，不知道是誰 */
export const AXES = {
  dealt: { name: '傷害', full: '傷害占整隊', of: s => s.damage / Math.max(1, s.teamDamage), usual: n => n.share, say: whole, slope: -.01, mid: 1.02, wide: .38 },
  join: { name: '參團', full: '參團', of: s => (s.kills + s.assists) / Math.max(1, s.teamKills), usual: n => n.join, say: whole, slope: -.12, mid: 1.03, wide: .18 },
  alive: { name: '存活', full: '一場陣亡', of: s => s.deaths, usual: n => n.deaths, say: v => v.toFixed(1), rate: true, less: true, slope: -.26, mid: .90, wide: .29, pad: .5 },
  taken: { name: '承傷', full: '每分鐘承傷', of: s => s.taken, usual: n => n.taken, say: int, each: true, slope: .54, mid: .91, wide: .28 },
  held: { name: '控場', full: '每分鐘控場', of: s => s.held, usual: n => n.held, say: v => `${v.toFixed(1)} 秒`, each: true, slope: -.19, mid: .91, wide: .49, pad: .06 },
  towers: { name: '拆塔', full: '一場拆塔', of: s => s.towers, usual: n => n.towers, say: int, slope: 0, mid: .93, wide: .88, pad: 300 },
}
/** 每種職業看重什麼，加起來是 1；沒寫的不算分，只給參考 */
const CARE = {
  Tank: { taken: .35, join: .30, held: .20, alive: .15 },
  Fighter: { dealt: .35, join: .20, taken: .15, alive: .15, towers: .15 },
  Assassin: { dealt: .40, alive: .30, join: .20, towers: .10 },
  Mage: { dealt: .40, alive: .25, join: .20, held: .15 },
  Marksman: { dealt: .40, alive: .30, join: .15, towers: .15 },
  Support: { join: .50, held: .25, alive: .25 },
}
const LONG = 17.5, MID = -.06, WIDE = .69   // 平均一場幾分鐘；幾項合起來之後，中間在哪、平常差多少

/** 常態分布：z 以下占幾成 */
export function below(z) {
  const t = 1 / (1 + .2316419 * Math.abs(z)), p = Math.exp(-z * z / 2) * .3989423 * t * (.3193815 + t * (-.3565638 + t * (1.781478 + t * (-1.821256 + t * 1.330274))))
  return z > 0 ? 1 - p : p
}
/** 贏過幾成 → S～D，和海克斯的叫法同一套 */
export const gradeOf = p => p >= .9 ? 'S' : p >= .7 ? 'A' : p >= .45 ? 'B' : p >= .2 ? 'C' : 'D'

const usualOf = (a, norm) => { const minutes = norm.length / 60, v = a.usual(norm), pad = a.pad ?? 0; return a.each ? v / minutes + pad : a.rate ? (v + pad) / minutes : v + pad }
/** 正中間在大家平均的幾倍：單獨一場看的是中間那一場，好幾場平均起來就越來越靠近大家的平均 */
const middle = (a, minutes, n) => Math.log(a.mid) / n + a.slope * Math.log(minutes / LONG)
/** 這個數字離中間幾個「平常的差距」，往上是比較好。minutes：一場打多久；n：幾場平均出來的 */
function zOf(a, value, norm, minutes, n = 1) {
  const pad = a.pad ?? 0, times = (a.rate ? (value + pad) / minutes : value + pad) / usualOf(a, norm)
  return Math.max(-3, Math.min(3, (a.less ? -1 : 1) * (Math.log(Math.max(.02, times)) - middle(a, minutes, n)) / a.wide))
}
/** 正中間的人，這一項是多少。寫出來的「大家」用這個，和位置同一套算法，才不會數字比大家好、位置卻在大家後面 */
function centre(a, norm, minutes, n) {
  const pad = a.pad ?? 0, v = usualOf(a, norm) * Math.exp(middle(a, minutes, n))
  return Math.max(0, a.rate ? v * minutes - pad : v - pad)
}
const mean = list => list.reduce((n, v) => n + v, 0) / Math.max(1, list.length)

/** 一場打得怎樣：離中間多遠。沒讀到兩隊的資料、還沒拿到大家的平均是 null */
function mark(g, norm, role) {
  if (!g.score?.teamDamage || !norm || !g.length) return null
  const minutes = g.length / 60
  return (Object.entries(CARE[role]).reduce((sum, [key, weight]) => {
    const a = AXES[key], value = a.of(g.score)
    return sum + weight * zOf(a, a.each ? value / minutes : value, norm, minutes)
  }, 0) - MID) / WIDE
}

/** 一位英雄全部的場次合起來。axes：六項都有，看重的在前面，不看重的 weight 是 0 */
export function stand(games, norm, role) {
  const seen = games.map(g => ({ g, z: mark(g, norm, role) })).filter(x => x.z != null)
  if (!seen.length) return null
  const sum = f => seen.reduce((n, x) => n + f(x.g), 0), minutes = sum(g => g.length) / 60 / seen.length, care = CARE[role]
  const axes = [...Object.keys(care), ...Object.keys(AXES).filter(key => !care[key])].map(key => {
    const a = AXES[key]
    // 自己的數字：占比是全部加起來再除，一分鐘多少的照時間攤
    const mine = key === 'dealt' ? sum(g => g.score.damage) / sum(g => g.score.teamDamage) : key === 'join' ? sum(g => g.score.kills + g.score.assists) / Math.max(1, sum(g => g.score.teamKills))
      : a.each ? sum(g => a.of(g.score)) / (minutes * seen.length) : sum(g => a.of(g.score)) / seen.length
    return { key, weight: care[key] ?? 0, name: a.name, full: a.full, say: a.say, mine, usual: centre(a, norm, minutes, seen.length), place: below(zOf(a, mine, norm, minutes, seen.length)) }
  })
  return { zs: seen.map(x => x.z), place: below(mean(seen.map(x => x.z))), axes, marks: new Map(seen.map(x => [x.g.id, below(x.z)])) }
}

/** 戰績、英雄、大家的平均一次拿齊。first：正在看的那一位，先拿他的。
 *  busy：還有幾位的平均正在拿，拿到一位主程式就說一聲 norms，那時叫 again() 換成新的。text：看得出戰績有沒有變 */
export async function book(first) {
  const ask = () => api(first ? `norms/${first}` : 'norms').then(usual => { b.norms = usual.champions; b.busy = usual.busy }, () => { b.busy = false })
  const roleOf = id => b.champions[id].roles[0], b = { norms: {}, busy: false, again: ask, roleOf, standOf: (id, own) => stand(own, b.norms[id], roleOf(id)) }
  const [champions, roles, all] = await Promise.all([res('champions'), res('roles'), api('games'), ask()])
  return Object.assign(b, { champions, roles, games: all.games.filter(g => champions[g.champion]), text: JSON.stringify(all.games) })
}

/** 生涯：全部合起來、每一種職業、每一位英雄（玩最多的在前面） */
export function career({ champions, games, roleOf, standOf }) {
  const all = played(games), told = all.filter(g => g.score), heroes = new Map()
  for (const g of all) (heroes.get(g.champion) ?? heroes.set(g.champion, []).get(g.champion)).push(g)
  const list = [...heroes].map(([id, own]) => ({ id, name: champions[id].name, role: roleOf(id), games: own, ...score(own), kda: kda(own), stand: standOf(id, own) }))
    .sort((a, b) => b.games.length - a.games.length || b.won - a.won)   // 一樣多的，最近玩的在前面
  const kinds = ROLES.map(role => {
    const own = list.filter(c => c.role === role), many = own.reduce((n, c) => n + c.games.length, 0), zs = own.flatMap(c => c.stand?.zs ?? [])
    return { role, games: many, part: many / Math.max(1, all.length), won: own.reduce((n, c) => n + c.won, 0), lost: own.reduce((n, c) => n + c.lost, 0), place: zs.length ? below(mean(zs)) : null }
  }).sort((a, b) => b.games - a.games)
  return { all, told, ...score(all), list, kinds }
}

/** 成就：每一座有三階（白銀、黃金、稜彩），現在到哪裡、是哪一場打出來的。games：同一種成績有好幾場時，每一場 */
export function feats({ champions, games, roleOf }) {
  const all = played(games), told = all.filter(g => g.score?.teamDamage), sum = f => told.reduce((n, g) => n + f(g.score), 0)
  const wan = v => v >= 1e4 ? `${+(v / 1e4).toFixed(1)} 萬` : int(v), times = v => `${int(v)} 次`
  const one = (key, name, steps, of, say) => { const game = told.reduce((best, g) => of(g.score) > (best ? of(best.score) : 0) ? g : best, null); return { key, name, steps, value: game ? of(game.score) : 0, say, game } }
  const many = (key, name, steps, value, say, games = []) => ({ key, name, steps, value, say, game: games[0] ?? null, games })
  let run = [], longest = []
  for (const g of all) { run = g.result === 'win' ? [...run, g] : []; if (run.length > longest.length) longest = run }
  const five = told.filter(g => g.score.pentas), four = told.filter(g => g.score.quadras || g.score.pentas), first = told.filter(g => g.score.best.includes('damage')), won = all.filter(g => g.result === 'win')
  return [
    one('damage', '單場傷害', [5e4, 1e5, 15e4], s => s.damage, wan),
    one('kills', '單場擊殺', [15, 25, 40], s => s.kills, int),
    many('streak', '連勝', [3, 5, 10], longest.length, v => `${v} 場`, longest),
    many('penta', '五殺', [1, 5, 20], sum(s => s.pentas), times, five),
    many('quadra', '四殺', [1, 10, 50], sum(s => s.quadras), times, four),
    many('first', '全場傷害最高', [5, 25, 100], first.length, times, first),
    one('part', '傷害占整隊', [.3, .4, .5], s => s.damage / s.teamDamage, whole),
    one('assists', '單場助攻', [20, 35, 50], s => s.assists, int),
    one('kda', '單場 KDA', [5, 10, 20], s => (s.kills + s.assists) / Math.max(1, s.deaths), v => v.toFixed(1)),
    one('taken', '單場承傷', [5e4, 8e4, 12e4], s => s.taken, wan),
    one('healed', '單場補血', [15e3, 3e4, 6e4], s => s.healed, wan),
    one('towers', '單場拆塔', [3e3, 6e3, 12e3], s => s.towers, int),
    many('pool', '用過的英雄', [25, 75, Object.keys(champions).length], new Set(all.map(g => g.champion)).size, v => `${v} 位`),
    many('kinds', '贏過的類型', [2, 4, 6], new Set(won.map(g => roleOf(g.champion))).size, v => `${v} 種`),
    many('slain', '總擊殺', [500, 2000, 1e4], sum(s => s.kills), int),
    many('games', '總場數', [50, 200, 1000], all.length, v => `${int(v)} 場`),
  ].map(f => ({ ...f, level: f.steps.filter(s => f.value >= s).length }))
}
