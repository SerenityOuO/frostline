// 和桌面主程式溝通。在一般瀏覽器裡開（開發時）就退回瀏覽器自己的做法。
export const host = window.chrome?.webview ?? null
const heard = new Map()
host?.addEventListener('message', e => { for (const fn of heard.get(e.data?.type) || []) fn(e.data.data) })

if (!host) window.frostlineDev = { emit: (type, data) => { for (const fn of heard.get(type) || []) fn(data) } } // 開發時手動推資料用

export const send = (type, data) => host?.postMessage({ type, data })
export function hear(type, fn) {
  if (!heard.has(type)) heard.set(type, new Set())
  heard.get(type).add(fn)
  return () => heard.get(type).delete(fn)
}
// 外部連結交給使用者自己的瀏覽器開
export function openOutside(e, url) {
  if (!host) return
  e.preventDefault()
  send('open', { url })
}
