// 幾個網站的平均。平均由主程式算好，這裡只把各站自己的數字整理成「國服」「台服」兩種講法。
import { pct } from '../core/format.js'


// ARAMKit 和 AramHex 收的都是國服，按場數合成一個
export function china({ sites }, key = 'winRate') {
  const list = [sites.aramkit, sites.aramhex].filter(Boolean), games = list.reduce((n, s) => n + s.games, 0)
  return games ? list.reduce((n, s) => n + s[key] * s.games, 0) / games : null
}
export const taiwan = ({ sites }, key = 'winRate') => sites.arammeta?.[key] ?? null
export const has = (rows, site) => rows.some(r => r.sites[site])


// 選取率、藍紅方只有 ARAMKit 有，照編號併進平均的列；拿不到就沒有這幾項。
// 誤差照份量算：國服兩站大多是同一批對局，場數加起來會把誤差畫得太小
export function withKit(rows, kit) {
  const more = new Map((kit ?? []).map(r => [r.id, r]))
  return rows.map(r => ({ ...more.get(r.id), ...r, sampleCount: r.evidence }))
}
// 三站都沒有的，數字是拿比較粗的資料估的
export const guessed = ({ sites }) => !sites.aramkit && !sites.aramhex && !sites.arammeta

// 排行表的國服、台服兩欄；只有一站時平均就是它，不用再列一次
export const siteCols = (rows, key = 'winRate', format = v => pct(v)) => !has(rows, 'aramhex') && !has(rows, 'arammeta') ? [] : [
  { key: 'cn', label: '國服', value: r => china(r, key), format },
  ...(has(rows, 'arammeta') ? [{ key: 'tw', label: '台服', value: r => taiwan(r, key), format }] : [])]
