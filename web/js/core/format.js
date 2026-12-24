const nf = new Intl.NumberFormat('zh-TW')
const signed = (v, d) => (v > 0 ? '+' : v < 0 ? '−' : '±') + Math.abs(v).toFixed(d)

export const pct = (v, d = 1) => (v == null ? '—' : (Math.round(v * 100 * 10 ** d + 1e-6) / 10 ** d).toFixed(d))
// 選取率很小時不要顯示成 0.0，看起來像沒人選
export const share = v => (v == null ? '—' : v > 0 && v < .0005 ? '<0.1' : pct(v))
export const delta = (v, d = 1) => {
  if (v == null) return '—'
  const r = Number((v * 100).toFixed(d))
  return signed(r, d)
}
export const int = v => (v == null ? '—' : nf.format(Math.round(v)))
export function big(v) {
  if (v == null) return '—'
  if (v >= 1e8) return `${(v / 1e8).toFixed(2)} 億`
  if (v >= 1e6) return `${nf.format(Math.round(v / 1e4))} 萬`
  if (v >= 1e4) return `${(v / 1e4).toFixed(1)} 萬`
  return nf.format(v)
}
export const clock = s => (s = Math.round(s), `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`)
export const day = iso => { const [, m, d] = iso.split('-').map(Number); return `${m} 月 ${d} 日` }

// 95% 誤差的一半寬度。樣本少的時候，畫面上的橫鬚會變長，提醒別太相信。
export const halfWidth = (p, n) => (n > 0 ? 1.96 * Math.sqrt(Math.max(p * (1 - p), 1e-6) / n) : 1)

export function when(ms) {
  const d = new Date(ms), days = Math.round((new Date().setHours(0, 0, 0, 0) - new Date(ms).setHours(0, 0, 0, 0)) / 864e5)
  return days <= 0 ? '今天' : days === 1 ? '昨天' : days < 7 ? `${days} 天前` : `${d.getMonth() + 1} 月 ${d.getDate()} 日`
}
