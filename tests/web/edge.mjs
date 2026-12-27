// 網頁測試共用的部分：假資料、假的主程式，加無畫面模式的 Edge（和正式版 WebView2 同一顆引擎）。不連外網，也不碰遊戲客戶端。
// 用法：node tools/test.mjs，和 C# 的一起跑；只想看一個檔就 node --test tests/web/select.test.mjs
import { before, beforeEach, after } from 'node:test'
import assert from 'node:assert/strict'
import http from 'node:http'
import { AsyncLocalStorage } from 'node:async_hooks'
import { existsSync } from 'node:fs'
import { readFile } from 'node:fs/promises'
import { extname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { BLOCKED, launch, link } from './browser.mjs'

export const ROOT = fileURLToPath(new URL('../../', import.meta.url))
const FIX = join(ROOT, 'tests', 'fixtures')
const TYPES = { '.html': 'text/html; charset=utf-8', '.css': 'text/css; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.json': 'application/json; charset=utf-8', '.svg': 'image/svg+xml', '.png': 'image/png', '.ttf': 'font/ttf', '.mp4': 'video/mp4', '.wav': 'audio/wav' }
const PICTURE = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAEAAAABACAIAAAAlC+aJAAAAT0lEQVR42u3PQQkAAAgEsCtpBStY3wi+hcEKLNXzWgQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQELgsakyEeisx74AAAAABJRU5ErkJggg==', 'base64')   // 64×64 的灰藍色。不用 SVG：一張就要開一份小文件，一頁一百張很慢
const STRIP = '<svg xmlns="http://www.w3.org/2000/svg" width="2688" height="136"><rect width="64" height="64" fill="#567"/></svg>'   // 時間軸的小圖：一格 112 寬，24 格
// 40 秒的假歌：一段小聲、一段大聲輪流，看得出波形
const SONG = (() => {
  const rate = 8000, n = rate * 40, body = Buffer.alloc(44 + n * 2)
  body.write('RIFF', 0); body.writeUInt32LE(36 + n * 2, 4); body.write('WAVEfmt ', 8); body.writeUInt32LE(16, 16); body.writeUInt16LE(1, 20); body.writeUInt16LE(1, 22)
  body.writeUInt32LE(rate, 24); body.writeUInt32LE(rate * 2, 28); body.writeUInt16LE(2, 32); body.writeUInt16LE(16, 34); body.write('data', 36); body.writeUInt32LE(n * 2, 40)
  for (let i = 0; i < n; i++) body.writeInt16LE(Math.round(Math.sin(i * .35) * (Math.floor(i / rate / 5) % 2 ? 24000 : 5000)), 44 + i * 2)
  return body
})()
export const read = async name => JSON.parse(await readFile(join(FIX, name), 'utf8'))
export const wait = ms => new Promise(r => setTimeout(r, ms))

/** live：/api/live 給哪一份範例；give：要換掉哪些 /api 的回答，null 是 404；asked：網頁問過的 /api；pictures：圖片拿不拿得到 */
/** ratings：打開「隱藏分」這個關掉的功能，下一次 open 才生效 */
export const view = { live: 'live_cards', give: {}, asked: [], pictures: true, ratings: false }
export const saved = [], errors = []
let opened = 0, settings, server, base, own, browser, context, page
const here = new AsyncLocalStorage(), spare = []   // spread 用的：現在在哪個視窗、多開的那幾個

// 只有高分段的樣本有完整的一位英雄（157），所以先找高分段那份，沒有才用全部分段的
function fileOf(path) {
  if (path === '/api/live') return `ui/${view.live}.json`
  if (path === '/api/ak/data/versions.json') return 'aramkit/versions.json'
  if (/^\/api\/(sources|about|update|games|games\/\d+|clips|clips\/sounds|avg\/.+|rating\/.+)$/.test(path)) return `ui/${path.slice(5).replaceAll('/', '_')}.json`
  if (/^\/api\/norms(\/\d+)?$/.test(path)) return 'ui/norms.json'
  const stats = path.match(/^\/api\/ak\/data\/[^/]+\/stats\/all\/(.+)$/), names = path.match(/^\/api\/ak\/.+\/resources\/(.+)$/)
  if (names) return `aramkit/res-${names[1]}`
  const name = stats?.[1].replace('/', '-')
  return name && [`aramkit/high-${name}`, `aramkit/all-${name}`].find(f => existsSync(join(FIX, f)))
}
// 平均的範例只有數字，照主程式的格式補上「用哪幾站算的」和份量；估出來的（三站都沒有）沒有份量
async function average(path) {
  const got = await read(fileOf(path))
  const fill = rows => { for (const r of rows) r.evidence = Math.max(...Object.values(r.sites).map(s => s?.games ?? 0)) }
  for (const { all, stages } of [got, got.augments ?? {}]) for (const rows of [all ?? [], ...Object.values(stages ?? {})]) fill(rows)
  fill(got.champions ?? [])
  return { sources: (view.give.sources ?? await read('ui/sources.json')).sources, ...got }
}
// 影片要能只拿一段，瀏覽器才跳得過去
function part(req, res, body, type = '.mp4') {
  const [, a, b] = req.headers.range?.match(/^bytes=(\d+)-(\d*)$/) ?? [], from = Number(a ?? 0), to = Math.min(Number(b || Infinity), body.length - 1)
  res.writeHead(a ? 206 : 200, { 'Content-Type': TYPES[type], 'Accept-Ranges': 'bytes', ...(a && { 'Content-Range': `bytes ${from}-${to}/${body.length}` }) })
  res.end(body.subarray(from, to + 1))
}
async function answer(req, res) {
  const path = decodeURIComponent(new URL(req.url, 'http://x').pathname)
  const KEEP = { 'Cache-Control': 'max-age=3600' }   // 每一頁都用同一批程式、樣式和圖，不用每次重拿
  const send = (type, body, more) => { res.writeHead(200, { 'Content-Type': TYPES[type], ...more }); res.end(body) }
  try {
    if (path === '/api/settings') {
      let body = ''
      for await (const c of req) body += c
      if (req.method === 'PUT') { saved.push(JSON.parse(body)); Object.assign(settings, JSON.parse(body)) }
      return send('.json', JSON.stringify(settings))
    }
    if (path.startsWith('/api/')) view.asked.push(path.slice(5))
    if (/^\/api\/(img|splash)\//.test(path) && view.pictures) return send('.png', PICTURE, KEEP)
    const clip = path.match(/^\/api\/clips\/[^/]+\/(wide|tall|poster|strip)$/)?.[1]
    if (clip === 'poster') return send('.png', PICTURE)
    if (clip === 'strip') return send('.svg', STRIP)
    if (clip && view.pictures) return part(req, res, await readFile(join(FIX, `ui/clip_${clip}.mp4`)))
    if (path.startsWith('/api/songs/')) return part(req, res, path.includes('壞掉') ? Buffer.from('壞掉') : SONG, '.wav')
    const given = view.give[path.slice(5)]
    if (given) return send('.json', JSON.stringify(given))
    if (given !== null && path.startsWith('/api/avg/')) return send('.json', JSON.stringify(await average(path)))
    if (path.startsWith('/api/')) return send('.json', await readFile(join(FIX, given === null ? '' : fileOf(path))))
    send(extname(path) || '.html', await readFile(join(ROOT, 'web', path === '/' ? 'index.html' : path)), KEEP)
  } catch { res.writeHead(404, { 'Content-Type': TYPES['.json'] }); res.end('{}') }
}

// 假裝成桌面主程式：記下網頁送來的話，也能推狀態過去
const SHELL = `{ const heard = []; window.chrome ??= {}; chrome.webview = { sent: [], postMessage: m => chrome.webview.sent.push(m), addEventListener: (_, fn) => heard.push(fn), emit: (type, data) => heard.forEach(fn => fn({ data: { type, data } })) } }`
export const tell = (type, data = null) => js(`chrome.webview.emit(${JSON.stringify(type)}, ${JSON.stringify(data)})`)
export const push = state => tell('live', state)
export const sent = () => js('chrome.webview.sent')
/** 記下頁面送了什麼出去（讀 asked），主程式的回答照 view.give */
export const watch = () => js(`window.asked = []; { const old = fetch; window.fetch = (u, o) => { if (o?.method === 'POST') asked.push([u.slice(5), JSON.parse(o.body)]); return old(u, o) } } void 0`)

const cdp = (method, params) => (here.getStore() ?? page)(method, params)
export async function js(expression) {
  const r = await cdp('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true })
  if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description || r.exceptionDetails.text)
  return r.result.value
}
export async function until(expression, what) {
  for (const from = performance.now(); performance.now() - from < 20e3; await wait(50)) if (await js(expression)) return   // 正常都在一秒內，留很多是給電腦很忙的時候
  assert.fail(`等不到：${what}（停在 ${await js('location.href')}）`)
}
export const size = (width, height = 900) => cdp('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 1, mobile: false })
/** 系統有沒有開「減少動畫」 */
export const calm = on => cdp('Emulation.setEmulatedMedia', { features: on ? [{ name: 'prefers-reduced-motion', value: 'reduce' }] : [] })
export async function open(path, ready, change = {}) {
  settings = { bracket: 'all', theme: 'dark', version: 'latest', motion: 'off', tierNames: 'words', overlaySelect: true, foeDamage: true, clips: false, clipStreak: 2, clipFolders: [], clipSounds: ['League of Legends'], clipMic: false, clipHeight: 1080, clipLimit: 20, ...change }
  saved.length = 0
  if (!view.pictures) { await cdp('Network.enable'); await cdp('Network.setCacheDisabled', { cacheDisabled: true }) }   // 圖要真的拿不到，不可以用先前記著的
  const n = ++opened   // 每次多一個號碼：只換 # 後面的話，頁面不會重新載入；也才分得出舊的那一頁走了沒
  await cdp('Page.navigate', { url: `${base}?${view.ratings ? 'ratings&' : ''}n=${n}${path}` })
  await until(`location.search.endsWith('n=${n}') && !!document.querySelector(${JSON.stringify(ready)})`, `${path} 的 ${ready}`)
  if (path.startsWith('#/settings')) await js(`(() => { const b = document.querySelector(${JSON.stringify(ready)}).closest('.block:not(.on)'); if (b) document.querySelector('#tab-' + b.id).click() })()`)   // 設定頁一次只看一類，先切到要看的那一類
}
/** 設定頁：換到哪一類 */
export const tab = id => js(`document.querySelector('#tab-${id}').click()`)
export async function click(selector, more = {}) {
  // 剛換好頁的那幾格，資料還在進來、位置還會動：連著三格都停在同一個地方才點，不然會點到旁邊
  const p = await js(`(async () => {
    for (let i = 0, still = 0, last = null; ; i++) {
      const e = [...document.querySelectorAll(${JSON.stringify(selector)})].find(e => e.checkVisibility()); if (!e) return null
      e.scrollIntoView({ block: 'center' })
      const r = e.getBoundingClientRect(), now = { x: r.x + r.width / 2, y: r.y + r.height / 2 }
      still = last && Math.hypot(now.x - last.x, now.y - last.y) < 1 ? still + 1 : 0
      if (still >= 2 || i > 30) return now
      last = now
      await new Promise(requestAnimationFrame)
    } })()`)
  assert.ok(p, `畫面上沒有 ${selector}`)
  for (const type of ['mousePressed', 'mouseReleased']) await cdp('Input.dispatchMouseEvent', { type, ...p, button: 'left', clickCount: 1, ...more })
}
/** 某個東西裡面的一點（左上角是 0,0，右下角是 1,1） */
export const spot = (selector, x = .5, y = .5) => js(`(() => { const r = document.querySelector(${JSON.stringify(selector)}).getBoundingClientRect(); return { x: r.x + r.width * ${x}, y: r.y + r.height * ${y} } })()`)
/** 在那裡轉滾輪，正的是往下 */
export const wheel = (at, deltaY) => cdp('Input.dispatchMouseEvent', { type: 'mouseWheel', ...at, deltaX: 0, deltaY })
/** 按住、拖過去、放開 */
export async function drag(from, to) { await hold(from, to); await drop(to) }
/** 甩一下：一口氣送出去，中間不等畫面 */
export const flick = (from, to) => Promise.all([['mousePressed', from], ['mouseMoved', { x: from.x + 9, y: from.y }], ['mouseMoved', to], ['mouseReleased', to]].map(([type, at]) => cdp('Input.dispatchMouseEvent', { type, ...at, button: 'left', buttons: type === 'mouseReleased' ? 0 : 1, clickCount: type === 'mouseMoved' ? 0 : 1 })))
/** 按住拖過去，先不放 */
export async function hold(from, to) {
  await cdp('Input.dispatchMouseEvent', { type: 'mousePressed', ...from, button: 'left', buttons: 1, clickCount: 1 })
  for (const t of [.3, .7, 1]) await pull({ x: from.x + (to.x - from.x) * t, y: from.y + (to.y - from.y) * t })
}
/** 按著的時候再移到別的地方 */
export async function pull(to) { await cdp('Input.dispatchMouseEvent', { type: 'mouseMoved', ...to, button: 'left', buttons: 1 }); await wait(30) }
export const drop = at => cdp('Input.dispatchMouseEvent', { type: 'mouseReleased', ...at, button: 'left', clickCount: 1 })
/** 真的把滑鼠移過去，樣式裡的 :hover 才會生效；不給就移到角落 */
export async function point(selector) {
  const p = selector ? await js(`(() => { const e = document.querySelector(${JSON.stringify(selector)}); e.scrollIntoView({ block: 'center' }); const r = e.getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + r.height / 2 } })()`) : { x: 1, y: 1 }
  await cdp('Input.dispatchMouseEvent', { type: 'mouseMoved', ...p })
  await wait(250)   // 淡入淡出
}
/** 滑鼠移到上面，等提示框出現，回傳裡面的字 */
export async function hint(selector) {
  await js(`document.querySelector('.tip')?.hidePopover(); document.querySelector(${JSON.stringify(selector)}).dispatchEvent(new PointerEvent('pointerenter'))`)
  await until(`document.querySelector('.tip')?.matches(':popover-open')`, `${selector} 的提示`)
  return js(`document.querySelector('.tip').innerText`)
}
export async function type(selector, text) { await click(selector); await cdp('Input.insertText', { text }) }
export async function press(key, code, more = {}) { for (const type of ['keyDown', 'keyUp']) await cdp('Input.dispatchKeyEvent', { type, key, code: key, windowsVirtualKeyCode: code, ...more }) }
// 用整數算四捨五入：直接對 55.65 取一位，浮點誤差會變成 55.6
export const percent = v => `${(Math.round(Math.round(v * 1e4) / 10) / 10).toFixed(1)}%`

// 在頁面裡執行。玩家、英雄、項目的名字太長時本來就用省略號，不算被切掉
function look() {
  const out = document.querySelector('#outlet'), page = document.querySelector('.page'), bad = new Set(), inks = []
  const edge = page.getBoundingClientRect().right - parseFloat(getComputedStyle(page).paddingRight)
  const say = e => `${e.className || e.parentElement.className || e.tagName}「${(e.textContent || e.alt || '').trim().slice(0, 14)}」`
  out.scrollTop = 0
  // 整塊比畫面還寬（右邊會被切掉）。裝飾的大圖、自己會捲的那一排不算
  const side = out.getBoundingClientRect().left + out.clientWidth, wide = e => e.getBoundingClientRect().right > side + 1
  for (const e of page.querySelectorAll('*')) if (wide(e) && !wide(e.parentElement) && e.checkVisibility() && !e.closest('[aria-hidden="true"]')) {
    let p = e.parentElement
    while (p !== out && !/auto|scroll/.test(getComputedStyle(p).overflowX)) p = p.parentElement
    if (p === out) bad.add(`比畫面寬：${say(e)}`)
  }
  for (const e of document.querySelectorAll('#titlebar *, #nav *, .page *')) {
    const words = [...e.childNodes].filter(n => n.nodeType === 3 && n.data.trim())
    if ((!words.length && e.tagName !== 'IMG') || e.closest('svg, .sr, .swarm, .clip-pic, .trophy-faces, .live.busy > .live-head') || !e.checkVisibility({ opacityProperty: true, visibilityProperty: true })) continue
    const range = document.createRange(), tall = parseFloat(getComputedStyle(e).lineHeight) || Infinity, area = e.closest('#titlebar, #nav, .live-foot') ?? page, frames = []
    for (let p = words.length ? e : e.parentElement; p !== out && p !== document.body; p = p.parentElement) { const how = getComputedStyle(p).overflowX; if (how !== 'visible') frames.push([p.getBoundingClientRect(), /auto|scroll/.test(how)]) }
    for (const box of words.length ? words.flatMap(n => { range.selectNodeContents(n); return [...range.getClientRects()] }) : [e.getBoundingClientRect()]) {
      let { left, right, top, bottom } = box
      const spare = words.length ? Math.max(0, bottom - top - tall) / 2 : 0   // 字型自己留的上下空白比行高還大，用行高算才準
      top += spare; bottom -= spare
      for (const [f, scrolls] of frames) {   // 外框裁掉的部分看不到，不算疊到別人；不能捲的框裁到字，字就看不全
        if (words.length && !scrolls && !e.matches('.who-name, .duel-name *, .label *, .fav-name, .game-name *, .mate-name') && (left < f.left - 1 || right > f.right + 1 || (top + bottom) / 2 > f.bottom)) bad.add(`字被切掉：${say(e)}`)
        left = Math.max(left, f.left); right = Math.min(right, f.right); top = Math.max(top, f.top); bottom = Math.min(bottom, f.bottom)
      }
      if (right - left < 1 || bottom - top < 1) continue
      if (right > (area === page ? edge : innerWidth) + 1 || left < -1) bad.add(`超出旁邊：${say(e)}`)
      inks.push({ e, area, word: !!words.length, left, right, top, bottom })
    }
  }
  // 頭像和頭像可以靠在一起
  for (let i = 0; i < inks.length; i++) for (let k = i + 1; k < inks.length; k++) {
    const a = inks[i], b = inks[k]
    if (a.e === b.e || a.area !== b.area || !(a.word || b.word)) continue
    const wide = Math.min(a.right, b.right) - Math.max(a.left, b.left), high = Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top)
    if (wide > 1.5 && high > 3) bad.add(`疊在一起：${say(a.e)} 和 ${say(b.e)}`)
  }
  return [...bad]
}
/** 現在這個畫面哪裡擠破了：會往旁邊捲、超出內容區、字被切掉、字和字或字和圖疊在一起。沒事就是空的 */
export const squeezed = () => js(`${LANDED}.then(${look})`)
// 關掉動畫時每個樣式變化仍是 1 毫秒的過場，要到下一格畫面才到位；電腦忙的時候那一格會晚 0.2 秒，量太早會看到還沒排好的樣子
const LANDED = `(async () => { while (document.getAnimations().some(a => a instanceof CSSTransition && a.playState === 'running')) await new Promise(requestAnimationFrame) })()`
// 比小視窗的下限（380）再窄一點到大螢幕，加上版面會換的界線（420、900、1200、全螢幕的 1700 和 1870）兩邊和大視窗的下限 960
export const WIDTHS = [360, 380, 400, 420, 460, 899, 900, 960, 1199, 1200, 1280, 1699, 1700, 1869, 1870, 1920, 2194]
/** 這幾件事分給幾個視窗同時做。open、size、js 都只動自己那個視窗，但 view 是大家共用的，做到一半不可以改 */
export async function spread(list, work, many = 3) {
  while (spare.length < Math.min(many, list.length) - 1) spare.push(await openWindow())
  const left = [...list], run = async () => { while (left.length) await work(left.shift()) }
  const ends = await Promise.allSettled([run(), ...spare.slice(0, many - 1).map(w => here.run(w, run))])
  for (const e of ends) if (e.status === 'rejected') throw e.reason
}
/** 每一頁在每一種寬度都打開一次，不可以擠破 */
export async function fits(pages, widths = WIDTHS) {
  const bad = []
  try {
    for (const [name, path, ready] of pages) {
      view.live = name
      await spread(widths, async width => {
        await size(width)
        await open(path, ready)
        for (const b of await squeezed()) bad.push(`${width} 寬的 ${path} ${b}`)
      })
    }
  } finally { await size(1240) }
  assert.deepEqual(bad, [])
}

async function openWindow() {
  const { targetId } = await browser('Target.createTarget', { url: 'about:blank', browserContextId: context, newWindow: true })
  const send = await link(`ws://${new URL(own?.url ?? process.env.FROSTLINE_EDGE).host}/devtools/page/${targetId}`, m => {
    if (m.method === 'Runtime.exceptionThrown') errors.push(m.params.exceptionDetails.exception?.description || m.params.exceptionDetails.text)
    else if (m.method === 'Runtime.consoleAPICalled' && ['error', 'warning'].includes(m.params.type)) errors.push(m.params.args.map(a => a.value ?? a.description).join(' '))
  })
  await Promise.all([send('Page.enable'), send('Runtime.enable'), send('Page.addScriptToEvaluateOnNewDocument', { source: SHELL }), send('Emulation.setFocusEmulationEnabled', { enabled: true })])
  return send
}

before(async () => {
  do {
    server?.close()
    server = http.createServer(answer)
    await new Promise(r => server.listen(0, '127.0.0.1', r))
  } while (BLOCKED.has(server.address().port))
  base = `http://127.0.0.1:${server.address().port}/`
  own = process.env.FROSTLINE_EDGE ? null : await launch()
  browser = await link(own?.url ?? process.env.FROSTLINE_EDGE)
  context = (await browser('Target.createBrowserContext', { disposeOnDetach: true })).browserContextId   // 斷線時，這個檔開的視窗會跟著收掉
  page = await openWindow()
  await size(1240)
})
// 每一項都從一樣的地方開始，前面跑過誰都沒差：tools/test.mjs 會把一個檔拆成幾份，每次拆的都不一樣
beforeEach(async () => {
  Object.assign(view, { live: 'live_cards', give: {}, pictures: true, ratings: false })
  view.asked.length = saved.length = 0
  await js(`try { localStorage.clear(); sessionStorage.clear() } catch { }`)   // 還沒開過頁的時候沒有東西可以清
  await Promise.all([size(1240), calm(false), cdp('Network.disable'), cdp('Input.dispatchMouseEvent', { type: 'mouseMoved', x: 1, y: 1 })])
})
after(async () => {
  for (const send of [page, ...spare, browser]) send?.close()
  server.closeAllConnections(); server.close()
  await own?.close()
})
