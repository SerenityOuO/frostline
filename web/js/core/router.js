// 網址形式：#/champions/157。上一頁的去處依「從哪裡來」決定：
//   從搜尋點內容（英雄、海克斯、裝備）→ 返回時回到搜尋，打過的字還在
//   從搜尋點功能（頁面、設定）→ 直接過去，返回到它平常的上一層
import { play, transition } from './motion.js'

const HOME = '/live'   // 打開程式第一個看到的，也是最上層
const routes = []
let outlet, current = null, token = 0, now = null   // now：現在這一頁是怎麼來的
export const hooks = { onRoute: () => {}, reopenSearch: () => {} }

export function route(pattern, meta, load) {
  const keys = []
  const re = new RegExp('^' + pattern.replace(/:(\w+)/g, (_, k) => { keys.push(k); return '([^/]+)' }) + '$')
  routes.push({ re, keys, meta, load })
}
const here = () => location.hash.replace(/^#/, '') || HOME
const parse = () => {
  const path = here()
  for (const r of routes) {
    const m = path.match(r.re)
    if (m) return { path, route: r, params: Object.fromEntries(r.keys.map((k, i) => [k, decodeURIComponent(m[i + 1])])) }
  }
  return { path: HOME, route: routes.find(r => r.re.test(HOME)), params: {} }
}

const scrolls = new Map()
const keyOf = () => history.state?.key ?? 0
let seq = Date.now()

// focus：到了那一頁之後要直接看到哪一項（例如設定頁的某個開關）。after：等這個好了才換上新的一頁
// instead：頂替現在這一頁，返回時會跳過它（播放頁左右換影片，返回是回清單）。畫面自己已經滑到位，直接換上，不另外淡入
export function go(path, { shared = null, from = null, focus = null, after = null, instead = false } = {}) {
  if (path === here()) {
    if (focus) { history.replaceState({ ...history.state, focus }, ''); current?.entered?.() }
    return
  }
  scrolls.set(keyOf(), outlet.scrollTop)
  if (instead) history.replaceState(now = { ...history.state, key: ++seq, focus }, '', '#' + path)
  else history.pushState(now = { key: ++seq, from, focus, parent: here() }, '', '#' + path)
  return show(shared, 0, after, instead)
}
// 上一頁，返回鈕和 Esc 都走這裡。不是從別頁過來的（例如剛打開程式）就去它平常的上一層，不留紀錄，再按才會繼續往上；到最上層就不動
export function back() {
  if (history.state?.parent) return history.back()
  const up = parse().route.meta.parent || HOME
  if (up === here()) return
  scrolls.set(keyOf(), outlet.scrollTop)
  history.replaceState(now = { key: ++seq, from: null, focus: null, parent: null }, '', '#' + up)
  return show(null, 0)
}
export const backLabel = () => {
  const s = history.state
  if (s?.from?.kind === 'search') return '返回搜尋'
  const parent = s?.parent && [...routes].find(r => r.re.test(s.parent))
  return parent ? `返回${parent.meta.title}` : `返回${routes.find(r => r.re.test(parse().route.meta.parent || HOME)).meta.title}`
}

async function show(shared, scrollTo, after, instead) {
  const mine = ++token
  const target = parse()
  const page = (await target.route.load()).default
  let view
  try { view = await page(target.params) } catch (e) { view = failure(e) }
  await after
  if (mine !== token) return view.dispose?.()   // 還沒換上去就又去了別的地方：準備好的收掉，不然它還聽著鍵盤
  const change = () => {
    current?.dispose?.()
    view.mount?.()   // 舊的那一頁已經拍下來了，要從那邊拿東西過來的現在才拿
    current = view
    outlet.classList.remove('sizing')
    outlet.replaceChildren(view.el)
    outlet.scrollTop = scrollTo
    document.title = `${view.title ?? target.route.meta.title} · 霜線`
    hooks.onRoute(target)
  }
  if (!after && current) view.meet?.(current.el)   // 舊的那一頁還在畫面上、還沒拍下來：兩頁都有的東西在這裡取一樣的名字，就會自己飛過去
  // 視窗剛換大小的不走換頁的動畫：那要先把整個畫面拍下來，還會被換大小打斷
  const moved = after ? change() : await transition(change, shared, view.home)
  if (after && !instead) play(view.el, [{ opacity: 0 }, { opacity: 1 }], 140)
  view.entered?.(moved)
}
function failure(e) {
  const el = document.createElement('section')
  el.className = 'page empty'
  el.innerHTML = '<h1>資料沒有載入</h1><p></p><button class="btn">再試一次</button>'
  el.querySelector('p').textContent = `${e.message}。請確認網路連線後再試。`
  el.querySelector('button').onclick = () => show(null, 0)
  return { el, title: '載入失敗' }
}
export const refresh = () => show(null, outlet.scrollTop)
export function start(el) {
  outlet = el
  now = history.state
  addEventListener('popstate', () => {
    const left = now
    now = history.state
    if (left?.from?.kind === 'search' && keyOf() < left.key) hooks.reopenSearch(left.from.q)   // 返回鈕、滑鼠側鍵都會走到這裡；往前一頁不算
    show(null, scrolls.get(keyOf()) ?? 0)
  })
  return show(null, 0)
}
// 站內連結共用：點下去時把頭像當成換頁的銜接點
export function link(el, path, portrait) {
  el.setAttribute('href', '#' + path)
  el.addEventListener('click', e => {
    if (e.ctrlKey || e.metaKey || e.button) return
    e.preventDefault()
    go(path, { shared: portrait || null })
  })
  return el
}
