import { h, sign, $ } from './core/dom.js'
import { RATINGS, small } from './core/features.js'
import { boot, state, set, onChange, warm, ZOOMS } from './core/data.js'
import { route, start, go, back, hooks, refresh } from './core/router.js'
import { openSearch, bindSearch, glass } from './ui/search.js'
import { host, send } from './core/host.js'
import { closeTip } from './ui/tooltip.js'
import { play } from './core/motion.js'
import { arrive, updateMark } from './ui/update.js'

arrive()   // 剛換成新版時，第一眼要接著換檔的畫面，不能等資料

const page = name => () => import(`./pages/${name}.js`)
route('/', { title: '總覽', nav: '/', parent: '/live' }, page('home'))
route('/champions', { title: '英雄', nav: '/champions', parent: '/' }, page('champions'))
route('/champions/:id', { title: '英雄', nav: '/champions', parent: '/champions' }, page('champion'))
route('/augments', { title: '海克斯', nav: '/augments', parent: '/' }, page('augments'))
route('/augments/:id', { title: '海克斯', nav: '/augments', parent: '/augments' }, page('augment'))
route('/items', { title: '裝備', nav: '/items', parent: '/' }, page('items'))
route('/items/:id', { title: '裝備', nav: '/items', parent: '/items' }, page('item'))
route('/odds', { title: '機率', nav: '/odds', parent: '/' }, page('odds'))
route('/maps', { title: '地圖', nav: '/maps', parent: '/' }, page('maps'))
route('/oddities', { title: '趣味', nav: '/oddities', parent: '/' }, page('oddities'))
route('/live', { title: '對局', nav: '/live' }, page('live'))
// 小視窗只有戰績，沒有生涯、成就和英雄分析。從大視窗按上一頁回到這幾頁，也是看戰績
const roomy = name => () => page(small() ? 'games' : name)()
route('/games', { title: '戰績', nav: '/games', parent: '/live' }, page('games'))
route('/career', { title: '生涯', nav: '/games', parent: '/live' }, roomy('career'))
route('/feats', { title: '成就', nav: '/games', parent: '/live' }, roomy('feats'))
route('/mine/:id', { title: '英雄分析', nav: '/games', parent: '/career' }, roomy('mine'))
if (RATINGS) route('/rating', { title: '隱藏分', nav: '/rating', parent: '/live' }, page('rating'))
if (RATINGS) route('/rating/:key', { title: '玩家', nav: '/rating', parent: '/rating' }, page('player'))
route('/videos', { title: '影片', nav: '/videos', parent: '/live' }, page('videos'))
route('/videos/mix', { title: '接成一支', nav: '/videos', parent: '/videos' }, page('mix'))
route('/videos/:id', { title: '影片', nav: '/videos', parent: '/videos' }, page('video'))
route('/settings', { title: '設定', nav: '/settings', parent: '/live' }, page('settings'))

// 對局是主畫面，資料站是第二層
const NAV = [
  [['/live', '對局'], ['/games', '戰績'], ['/videos', '影片'], ...(RATINGS ? [['/rating', '隱藏分']] : [])],
  [['/', '總覽'], ['/champions', '英雄'], ['/augments', '海克斯'], ['/items', '裝備'], ['/odds', '機率'], ['/maps', '地圖'], ['/oddities', '趣味']],
  [['/settings', '設定']],
]

function theme() {
  if (state.theme === 'system') delete document.documentElement.dataset.theme
  else document.documentElement.dataset.theme = state.theme
  document.documentElement.dataset.motion = state.motion === 'off' ? 'off' : 'on'
  document.documentElement.dataset.font = state.font ?? 'sans'
}

// 兩種大小：小視窗擺在旁邊看對局，展開之後查資料。大小由主程式記住，這裡只說要哪一種
let studied = '/'   // 上次看的資料頁
// 視窗一變大小，整頁都要重排，而舊的那一頁馬上就要換掉：先收起來不排，等視窗換好、新的一頁也好了才一起出現
let sizing = false
const resize = small => async () => {
  if (sizing) return
  sizing = true
  const outlet = $('#outlet'), top = outlet.scrollTop
  outlet.classList.add('sizing')
  await new Promise(done => { requestAnimationFrame(() => setTimeout(done)); setTimeout(done, 60) })   // 先畫一格收起來的
  const sized = new Promise(done => { addEventListener('resize', done, { once: true }); setTimeout(done, host ? 400 : 0) })
  send('size', { small })
  try { await go(small ? '/live' : studied, { after: sized }) } catch {}   // 換頁沒成功也要把畫面放回來
  await sized
  if (outlet.classList.contains('sizing')) {   // 本來就在那一頁，不會換頁
    outlet.classList.remove('sizing')
    outlet.scrollTop = top
    play(outlet.firstChild, [{ opacity: 0 }, { opacity: 1 }], 140)
  }
  sizing = false
}

// 標題列的圖示：影片、資料、設定、小視窗（大視窗的右下角有一個小的）
const FILM = ['M3.8 2.9h8.4a2.2 2.2 0 0 1 2.2 2.2v5.8a2.2 2.2 0 0 1-2.2 2.2h-8.4a2.2 2.2 0 0 1-2.2-2.2v-5.8a2.2 2.2 0 0 1 2.2-2.2z', 'M6.8 5.9v4.2l3.4-2.1z']
const BARS = ['M3.2 13.4v-3.8', 'M8 13.4v-10.8', 'M12.8 13.4v-6.8']
const GEAR = ['M6.26 3.21L6.63 1.54L9.37 1.54L9.74 3.21A5.1 5.1 0 0 1 11.28 4.09L12.90 3.58L14.28 5.96L13.02 7.11A5.1 5.1 0 0 1 13.02 8.89L14.28 10.04L12.90 12.42L11.28 11.91A5.1 5.1 0 0 1 9.74 12.79L9.37 14.46L6.63 14.46L6.26 12.79A5.1 5.1 0 0 1 4.72 11.91L3.10 12.42L1.72 10.04L2.98 8.89A5.1 5.1 0 0 1 2.98 7.11L1.72 5.96L3.10 3.58L4.72 4.09A5.1 5.1 0 0 1 6.26 3.21z', 'M10 8a2 2 0 1 1-4 0a2 2 0 0 1 4 0']
const CORNER = ['M3.8 2.6h8.4a2.2 2.2 0 0 1 2.2 2.2v6.4a2.2 2.2 0 0 1-2.2 2.2h-8.4a2.2 2.2 0 0 1-2.2-2.2v-6.4a2.2 2.2 0 0 1 2.2-2.2z', 'M8.8 8.4h3v2.2h-3z']

// 霜線的標誌：一根羽毛，落在一條線上
const MARK = `<svg viewBox="0 -1.8 24 22" aria-hidden="true"><defs><linearGradient id="frost" x1="0" y1="1" x2="1" y2="0"><stop stop-color="#3fb4d8"/><stop offset=".55" stop-color="#7a8ee6"/><stop offset="1" stop-color="#b264f5"/></linearGradient></defs>
<path class="feather" fill="url(#frost)" d="M1.6 15.9C3.1 10.8 6.3 7.8 10.5 7.8C14.9 7.8 18.9 7.6 22.3 2.6C21.6 7.3 18.6 11.6 14.7 11.6C11.9 11.6 11 10.6 8.7 11.1C5.9 11.6 3.8 13.4 2.5 15.9Z"/><path class="rime" pathLength="1" d="M.8 17.6h22.4"/></svg>`

// 標題列除了「更新」都不寫字，只有圖示（使用者定的）：左邊是標誌，要按的都收在右邊。名稱留給讀螢幕和滑鼠停著的時候
function chrome() {
  const act = type => () => send(type)
  const to = (at, name, paths, onClick, title) => h('button', { class: `act small-only ${at}`, type: 'button', 'aria-label': name, title: title ?? name, onClick }, sign(...paths))
  $('#titlebar').append(
    h('button', { class: 'brand', type: 'button', 'aria-label': '霜線，回到對局', onClick: () => go('/live') }, Object.assign(h('i', { class: 'mark' }), { innerHTML: MARK })),
    h('span', { class: 'grow' }), updateMark(),
    h('button', { class: 'act find', type: 'button', 'aria-label': '搜尋', title: '搜尋（Ctrl K）', onClick: () => openSearch() }, glass()),
    to('at-videos', '影片', FILM, () => go('/videos')), to('at-data', '資料', BARS, resize(false), '展開成大視窗查資料'), to('at-settings', '設定', GEAR, () => go('/settings')),
    h('button', { class: 'act wide-only', type: 'button', 'aria-label': '小視窗', title: '收成擺在旁邊的小視窗', onClick: resize(true) }, sign(...CORNER)),
    ...(host ? [h('div', { class: 'win' },
      h('button', { type: 'button', 'aria-label': '最小化', onClick: act('minimize') }, h('i', { class: 'w-min' })),
      h('button', { class: 'wide-only', type: 'button', 'aria-label': '放大或還原', onClick: act('maximize') }, h('i', { class: 'w-max' })),
      h('button', { type: 'button', 'aria-label': '收到系統匣', class: 'x', onClick: act('close') }, h('i', { class: 'w-x' })))] : []))
}

// 標題列空白的地方：拖著走、按兩下放大或還原、按右鍵出視窗選單。真的做的是主程式。
// 不用 CSS 的 app-region：WebView2 每換一次頁都要為它忙 2 秒，那段時間按什麼都沒反應
function grip(bar) {
  const empty = e => !e.target.closest('button, a, input')
  let from = null
  bar.addEventListener('pointerdown', e => { from = e.button === 0 && e.pointerType === 'mouse' && empty(e) ? e : null })
  addEventListener('pointermove', e => {
    if (!from) return
    if (!(e.buttons & 1)) { from = null; return }
    if (Math.hypot(e.screenX - from.screenX, e.screenY - from.screenY) < 3) return   // 只是點一下
    from = null
    send('drag')
  })
  addEventListener('pointerup', () => { from = null })
  bar.addEventListener('dblclick', e => { if (empty(e)) send('twice') })
  bar.addEventListener('contextmenu', e => { if (empty(e)) { e.preventDefault(); send('menu') } })
}

function navigation() {
  const mark = h('span', { class: 'nav-mark', 'aria-hidden': 'true' })
  const links = new Map()
  const nav = $('#nav')
  nav.append(mark)
  NAV.forEach((group, i) => nav.append(h('div', { class: 'nav-group' + (i === NAV.length - 1 ? ' last' : '') }, group.map(([path, label]) => {
    const a = h('a', { href: '#' + path, onClick: e => { e.preventDefault(); go(path) } }, label)
    links.set(path, a)
    return a
  }))))
  const point = instant => {
    const on = nav.querySelector('a[aria-current]')
    if (!on) return
    if (instant) mark.style.transition = 'none'
    mark.style.transform = `translateY(${on.getBoundingClientRect().top - nav.getBoundingClientRect().top + on.offsetHeight / 2 - mark.offsetHeight / 2}px)`
    if (instant) requestAnimationFrame(() => { mark.style.transition = '' })
  }
  new ResizeObserver(() => point(true)).observe(nav)   // 視窗變大變小，選單的間距和最底下「設定」的位置都會變
  hooks.onRoute = ({ route }) => {
    closeTip()
    document.body.dataset.page = route.meta.nav
    if (!['/live', '/games', '/videos', '/rating', '/settings'].includes(route.meta.nav)) studied = route.meta.nav
    for (const [p, a] of links) p === route.meta.nav ? a.setAttribute('aria-current', 'page') : a.removeAttribute('aria-current')
    point()
  }
}

// Esc 是上一頁，和返回鈕同一條路。有東西開著就先關那個，在打字就先清掉字
function leave(e) {
  if (e.repeat || e.isComposing || document.querySelector('dialog[open], :popover-open:not(.tip)')) return
  const field = e.target.closest?.('input:not([type="radio"], [type="checkbox"], [type="range"])')
  if (!field) return setTimeout(() => { if (!e.defaultPrevented) back() })   // 這一頁自己要用 Esc 的先用，例如離開全螢幕、取消勾選
  if (!field.value) return field.blur()
  field.value = ''
  field.dispatchEvent(new Event('input', { bubbles: true }))
}
// Ctrl 加 + 放大、加 − 縮小、加 0 回到原來的大小。和設定頁的「大小」同一個，真的放大的是主程式
const STEPS = { '+': 1, '=': 1, '-': -1, _: -1, 0: 0 }, KEYS = { Equal: 1, NumpadAdd: 1, Minus: -1, NumpadSubtract: -1, Digit0: 0, Numpad0: 0 }
addEventListener('keydown', e => {
  if (e.key === 'Escape') return leave(e)
  const step = e.ctrlKey && !e.altKey ? STEPS[e.key] ?? KEYS[e.code] : undefined
  if (step === undefined) return
  e.preventDefault()
  const now = state.zoom ?? 100, next = step ? ZOOMS[ZOOMS.indexOf(now) + step] : 100
  if (next && next !== now) set({ zoom: next })
})

addEventListener('pointerover', e => { if (e.target.closest?.('.at-settings, .nav a[href="#/settings"]') && !e.target.closest('[aria-current]')) warm('broadcast', 'clips/sounds') })

// 內容捲到玻璃底下了，標題列的下緣才畫那條細線
$('#outlet').addEventListener('scroll', e => document.body.classList.toggle('scrolled', e.target.scrollTop > 2), { passive: true })

await boot()
theme()
chrome()
grip($('#titlebar'))
navigation()
bindSearch()
hooks.reopenSearch = q => openSearch(q)
onChange(patch => { theme(); if ('bracket' in patch || 'version' in patch) refresh() })
matchMedia('(max-width: 899px)').addEventListener('change', () => { if (/^#\/(career|feats|mine)/.test(location.hash) && !sizing) refresh() })   // 介面放大到裝不下，或縮回來：換成裝得下的那一頁
start($('#outlet'))
