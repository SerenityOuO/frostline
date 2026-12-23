// 出裝怎麼挑。英雄頁、對局頁都用這一套，AdviceBuilder.cs（寫進遊戲商店的那幾份）也照這個挑，三個地方才會一樣。
import { reliable } from './things.js'

// 至少這麼多比例的人這樣出才算常見；滿這麼多場，勝率才拿來比高低
const COMMON = .05, PLENTY = 10000

// 第一套就是代表這一派的：這一派至少 5% 的人這樣出、也滿 1 萬場的在前，照勝率排；其他的照人多排
const solid = p => p.pickRate >= COMMON && p.sampleCount >= PLENTY
export const profiles = style => [...(style?.profiles || [])].sort((a, b) => solid(b) - solid(a) || (solid(a) ? b.winRate - a.winRate : b.sampleCount - a.sampleCount))

// 值得各給一套的流派，最多三派，第一派是平常該出的。至少 5% 的人這樣出才算；排除聯動那份少算了拿到相關海克斯的人（法洛士的特效只剩一半），所以全部的對局有 5% 也算。
// 來源排第一的一定有，別派要滿 1 萬場、勝率又高 1 個百分點以上才取代它當第一派。其他的滿 1 萬場的優先，再照勝率
export function styles({ filtered, unfiltered }) {
  const often = a => a.pickRate >= COMMON, set = a => profiles(a)[0], plenty = a => set(a).sampleCount >= PLENTY
  const all = filtered.archetypes.filter((a, i) => (!i || often(a) || unfiltered.archetypes.some(u => u.key === a.key && often(u))) && set(a))
  if (!all.length) return []
  const [first] = all
  all.sort((a, b) => plenty(b) - plenty(a) || set(b).winRate - set(a).winRate)
  const lead = plenty(all[0]) && set(all[0]).winRate - set(first).winRate >= .01 ? all[0] : first
  const three = [lead, ...all.filter(a => a !== lead)].slice(0, 3)
  if (!three.includes(first)) three[2] = first
  return three
}

export function route(profile, items, way = 0) {
  const r = profile.routes[way]
  return {
    start: reliable(r?.starters), boots: reliable(r?.boots),
    order: (r?.purchaseOrder || profile.itemSet).map(i => i.id),
    later: (r?.laterItems || []).filter(l => l.pickRate >= .03 && items[l.item.id]).slice(0, 6),
  }
}
