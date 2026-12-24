import { h, $ } from './core/dom.js'
import { RATINGS } from './core/features.js'
import { api, boot, lag, state, set, onChange, matches } from './core/data.js'
import { route, start, go, hooks, refresh } from './core/router.js'
import { segmented } from './ui/controls.js'
import { openSearch, bindSearch } from './ui/search.js'
import { host, send, hear } from './core/host.js'
import { closeTip, tooltip } from './ui/tooltip.js'
import { arrive, updateMark } from './ui/update.js'
import { big, day } from './core/format.js'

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
route('/games', { title: '戰績', nav: '/games', parent: '/live' }, page('games'))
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
}

// 兩種大小：小視窗擺在旁邊看對局，展開之後查資料。大小由主程式記住，這裡只說要哪一種
let studied = '/'   // 上次看的資料頁
const resize = small => () => { send('size', { small }); go(small ? '/live' : studied) }

function chrome() {
  const act = type => () => send(type)
  const bracket = segmented({
    label: '資料範圍', compact: true, value: state.bracket,
    options: [{ value: 'all', label: '全分段' }, { value: 'high', label: '高分段' }],
    onChange: v => set({ bracket: v }),
  })
  const meta = h('span', { class: 'meta' })
  let game = null
  const paint = () => {
    const late = lag(game)
    meta.textContent = late || `${state.info.version} 版`
    meta.classList.toggle('late', !!late)
  }
  const live = s => { if (s.gameVersion !== game) { game = s.gameVersion; paint() } }
  tooltip(meta, () => h('p', { class: 'num' }, `${big(matches())}場，${day(state.info.dataDate)}更新`))
  paint(); onChange(patch => { paint(); if ('bracket' in patch) bracket.set(state.bracket) })
  hear('live', live); api('live').then(live).catch(() => {})
  $('#titlebar').append(
    h('button', { class: 'brand small-only', type: 'button', 'aria-label': '霜線，回到對局', onClick: () => go('/live') }, '霜線'),
    h('button', { class: 'find', type: 'button', 'aria-label': '搜尋', onClick: () => openSearch() }, h('span', { class: 'small-only' }, '搜尋'), h('span', { class: 'wide-only' }, '搜尋英雄、海克斯、裝備或功能'), h('kbd', { class: 'wide-only' }, 'Ctrl K')),
    h('span', { class: 'grow' }), meta, bracket, updateMark(),
    h('button', { class: 'tab at-videos small-only', type: 'button', onClick: () => go('/videos') }, '影片'),
    h('button', { class: 'tab small-only', type: 'button', title: '展開成大視窗查資料', onClick: resize(false) }, '資料'),
    h('button', { class: 'tab at-settings small-only', type: 'button', onClick: () => go('/settings') }, '設定'),
    h('button', { class: 'tab wide-only', type: 'button', title: '收成擺在旁邊的小視窗', onClick: resize(true) }, '小視窗'),
    ...(host ? [h('div', { class: 'win' },
      h('button', { type: 'button', 'aria-label': '最小化', onClick: act('minimize') }, h('i', { class: 'w-min' })),
      h('button', { class: 'wide-only', type: 'button', 'aria-label': '放大或還原', onClick: act('maximize') }, h('i', { class: 'w-max' })),
      h('button', { type: 'button', 'aria-label': '收到系統匣', class: 'x', onClick: act('close') }, h('i', { class: 'w-x' })))] : []))
}

function navigation() {
  const mark = h('span', { class: 'nav-mark', 'aria-hidden': 'true' })
  const links = new Map()
  const nav = $('#nav')
  nav.append(h('div', { class: 'brand' }, '霜線'), mark)
  NAV.forEach((group, i) => nav.append(h('div', { class: 'nav-group' + (i === NAV.length - 1 ? ' last' : '') }, group.map(([path, label]) => {
    const a = h('a', { href: '#' + path, onClick: e => { e.preventDefault(); go(path) } }, label)
    links.set(path, a)
    return a
  }))))
  hooks.onRoute = ({ route }) => {
    closeTip()
    document.body.dataset.page = route.meta.nav
    if (!['/live', '/games', '/videos', '/rating', '/settings'].includes(route.meta.nav)) studied = route.meta.nav
    for (const [p, a] of links) p === route.meta.nav ? a.setAttribute('aria-current', 'page') : a.removeAttribute('aria-current')
    const on = links.get(route.meta.nav)
    if (on) mark.style.transform = `translateY(${on.getBoundingClientRect().top - nav.getBoundingClientRect().top + on.offsetHeight / 2 - 9}px)`
  }
}

await boot()
theme()
chrome()
navigation()
bindSearch()
hooks.reopenSearch = q => openSearch(q)
onChange(patch => { theme(); if ('bracket' in patch || 'version' in patch) refresh() })
start($('#outlet'))
