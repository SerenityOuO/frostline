// 最小的畫面工具：不用框架，直接建節點。
export function h(tag, props, ...kids) {
  const el = document.createElement(tag)
  if (props) {
    for (const [k, v] of Object.entries(props)) {
      if (v == null || v === false) continue
      if (k === 'class') el.className = v
      else if (k === 'style') for (const [p, s] of Object.entries(v)) el.style.setProperty(p, s)
      else if (k === 'data') Object.assign(el.dataset, v)
      else if (k.startsWith('on')) el.addEventListener(k.slice(2).toLowerCase(), v)
      else if (k in el && typeof v !== 'string') el[k] = v
      else el.setAttribute(k, v === true ? '' : v)
    }
  }
  append(el, kids)
  return el
}
export function append(el, kids) {
  for (const kid of kids.flat(Infinity)) if (kid != null && kid !== false) el.append(kid)
  return el
}
export const $ = (sel, root = document) => root.querySelector(sel)
/** 大圖先解好再換頁：第一次拿出來要解一陣子，換到一半才解，畫面會頓一下。太久就先換，圖晚點自己出現 */
export const decoded = (...urls) => Promise.race([Promise.all(urls.map(src => Object.assign(new Image(), { src }).decode().catch(() => {}))), new Promise(go => setTimeout(go, 250))])
/** 線條畫的小圖示，跟著字的顏色。每一段是 16×16 裡的一條路徑 */
export function sign(...paths) {
  const make = tag => document.createElementNS('http://www.w3.org/2000/svg', tag), s = make('svg')
  s.setAttribute('viewBox', '0 0 16 16'); s.setAttribute('class', 'sign'); s.setAttribute('aria-hidden', 'true')
  for (const d of paths) { const p = make('path'); p.setAttribute('d', d); s.append(p) }
  return s
}
// 換成這幾個、照這個順序。沒變的不動：整批抽掉再放回去，捲到一半的頁面會跳回最上面，焦點也會不見
export function arrange(el, nodes) {
  nodes.forEach((node, i) => { if (el.children[i] !== node) el.insertBefore(node, el.children[i] ?? null) })
  while (el.children.length > nodes.length) el.lastElementChild.remove()
}

// 資料網站的圖都走本機快取。對局中不連網，沒存過的會拿不到：換成透明的，留下外框和底色，不要露出破圖
const BLANK = 'data:image/gif;base64,R0lGODlhAQABAAAAACH5BAEKAAEALAAAAAABAAEAAAICTAEAOw=='
const clear = e => { if (e.target.src !== BLANK) e.target.src = BLANK }
export const img = (asset, size, alt = '') =>
  h('img', { src: `/api/img/${asset}`, width: String(size), height: String(size), alt, loading: 'lazy', decoding: 'async', draggable: 'false', onError: clear })
