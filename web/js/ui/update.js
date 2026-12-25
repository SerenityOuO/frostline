// 霜線自己的更新：標題列的「更新」、點開的卡片、換檔時整個視窗的畫面、設定頁的兩列。
// 都是同一條線：左端的豎線是現在的版本，點往右走到底就是新版，和其他頁「往右是比較好」同一套看法。
// 什麼時候下載、什麼時候換都由主程式決定，這裡只負責畫。
import { h, $ } from '../core/dom.js'
import { api, state, set, onChange } from '../core/data.js'
import { hear, send } from '../core/host.js'
import { EASE, play, still } from '../core/motion.js'
import { segmented } from './controls.js'
import { closeTip, tooltip } from './tooltip.js'

const pause = ms => new Promise(r => setTimeout(r, ms))
const post = (what, body) => api(`update/${what}`, { method: 'POST', body: JSON.stringify(body ?? {}) })
const listeners = new Set()
let now = null       // 主程式最後說的狀況
let called = false   // 按了右下角的通知，要把卡片打開。只說一次，標題列還沒畫好就先記著
const tell = next => { now = next; called ||= !!next.show; for (const fn of listeners) fn(next); return next }
const refresh = () => api('update').then(tell, () => null)

/** 版本線。to(0～1)：點走到哪 */
export function track(was, will) {
  const el = h('div', { class: 'track' }, h('span', { class: 'num was' }, was), h('span', { class: 'num will' }, will),
    h('div', { class: 'rail' }, h('i', { class: 'way' }), h('i', { class: 'stem' }), h('i', { class: 'base' }), h('i', { class: 'pt' }, h('b'))))
  el.to = v => { el.style.setProperty('--v', v); return el }
  return el.to(0)
}

const news = changes => h('ul', { class: 'news' }, changes.map(c => { const li = h('li', null, c.name); return c.about ? tooltip(li, () => h('p', null, c.about)) : li }))

// ── 標題列 ──

// 有新版就說，全自動也一樣：想現在換的人按了就換，不按也會自己換。選角和對局中都不提，打完再出現
const WORDS = { downloading: '下載中', ready: '更新', failed: '沒有更新成功', done: '已更新' }
const SHORT = { failed: '沒換成' }, narrow = matchMedia('(max-width: 479px)')   // 最窄的小視窗放不下整句
const worth = s => WORDS[s?.state] && !s.busy && !s.seen && !(state.updates === 'off' && (s.state === 'ready' || s.state === 'downloading')) ? s.state : ''
export function updateMark() {
  const word = h('span'), el = h('button', { class: 'tab fresh', type: 'button', hidden: true, onClick: () => open(el) }, h('i'), word)
  let shown = ''
  const draw = s => {
    const next = worth(s)
    if (next !== shown) {
      const first = !shown
      shown = next
      el.hidden = !next
      if (!next) return
      el.dataset.state = next
      if (first) appear(el)
    }
    if (next) {
      const part = next === 'downloading' ? `${Math.floor(s.progress * 100)}%` : ''
      const full = part ? `${WORDS[next]} ${part}` : WORDS[next]
      word.textContent = narrow.matches ? part || SHORT[next] || full : full
      el.setAttribute('aria-label', full)
    }
    el.style.setProperty('--p', next === 'downloading' ? s.progress : 1)
    if (card?.matches(':popover-open')) card.follow(s)
    if (called && next) { called = false; if (!card?.matches(':popover-open')) open(el) }
  }
  listeners.add(draw)
  narrow.addEventListener('change', () => draw(now))
  onChange(p => { if ('updates' in p) draw(now) })
  hear('update', async d => {
    if (d?.arrived) return settle()
    await refresh()
    if (d?.turn) turn(!!d.asked)
  })
  refresh()
  return el
}
// 一條線從標題列底下掃過去，字才跟著出現
function appear(el) {
  const bar = el.parentElement
  if (!bar || still()) return
  const line = h('i', { class: 'sweep', 'aria-hidden': 'true' })
  bar.append(line)
  play(line, [{ transform: 'scaleX(0)', opacity: 1 }, { transform: 'none', opacity: 1, offset: .7 }, { transform: 'none', opacity: 0 }], 1100)?.finished.then(() => line.remove(), () => line.remove())
  play(el, [{ opacity: 0, transform: 'translateX(-8px)' }, { opacity: 1, transform: 'none' }], 420, 380)
}

// ── 點開的卡片 ──

let card
function open(anchor) {
  closeTip()
  if (card?.matches(':popover-open')) return card.hidePopover()
  card?.remove()
  const line = track(now.from, now.to).to({ done: 1, downloading: now.progress }[now.state] ?? 0)
  line.classList.toggle('undone', now.state === 'failed')
  const act = now.state === 'done' ? null : h('button', { class: 'btn', type: 'button', onClick: () => turn(true, line) }, now.state === 'failed' ? '再試一次' : '更新並重開')
  card = h('div', { class: 'fresh-card', popover: 'auto', role: 'dialog', 'aria-label': `霜線 ${now.to}` }, line, now.state === 'failed' ? h('p', { class: 'why' }, now.problem) : news(now.changes ?? []), act)
  let loading = now.state === 'downloading'
  if (loading) { act.disabled = true; act.textContent = '下載中' }
  // 開著的時候下載完了：線回到起點，按鈕變成可以按
  card.follow = s => {
    if (!loading) return
    if (s.state === 'downloading') return void line.to(s.progress)
    if (s.state !== 'ready') return card.hidePopover()
    loading = act.disabled = false
    act.textContent = '更新並重開'
    line.to(0)
  }
  document.body.append(card)
  card.showPopover()
  card.style.setProperty('--right', `${Math.round(innerWidth - anchor.getBoundingClientRect().right - 12)}px`)
  play(card, [{ opacity: 0, transform: 'translateY(-10px) scale(.985)' }, { opacity: 1, transform: 'none' }], 320)
  play(line.querySelector('.way'), [{ transform: 'scaleX(0)' }, { transform: 'none' }], 620, 80)
  play(line.querySelector('.will'), [{ opacity: 0 }, { opacity: 1 }], 320, 420)
  card.querySelectorAll('.news li').forEach((li, i) => play(li, [{ opacity: 0, transform: 'translateY(6px)' }, { opacity: 1, transform: 'none' }], 320, 140 + i * 40))
  if (now.state === 'done' || now.state === 'failed') card.addEventListener('toggle', e => { if (e.newState === 'closed') post('seen').then(tell, () => {}) })   // 看過就不再掛在標題列
}

// ── 換檔：線畫到視窗正中間，其他東西淡掉。然後換檔程式在同一個位置接著畫；新版打開後先畫一樣的，再淡入平常的畫面 ──

function curtain(was, will, v = 0) {
  const line = track(was, will).to(v), cover = h('div', { class: 'turning', popover: 'manual', role: 'status', 'aria-label': `正在換成 ${will}` }, line)
  document.body.append(cover)
  cover.showPopover()
  return [cover, line]
}

/** asked：使用者自己按的。from：卡片裡的那條線，有的話就讓它長成整個視窗 */
async function turn(asked, from) {
  if ($('.turning') || !now?.to) return
  closeTip()
  const [cover, line] = curtain(now.from, now.to)
  play(cover, [{ backgroundColor: 'transparent' }, { backgroundColor: getComputedStyle(cover).backgroundColor }], 420)
  let gone = []
  if (from) {
    for (const c of ['.was', '.will', '.way', '.base', '.pt b']) {
      const big = line.querySelector(c), a = from.querySelector(c).getBoundingClientRect(), b = big.getBoundingClientRect()
      play(big, [{ transformOrigin: '0 0', transform: `translate(${a.left - b.left}px, ${a.top - b.top}px) scale(${a.width / b.width}, ${a.height / b.height})` }, { transformOrigin: '0 0', transform: 'none' }], 620)
    }
    from.style.visibility = 'hidden'
    gone = [...card.children].filter(el => el !== from).map(el => el.animate([{ opacity: 1 }, { opacity: 0 }], { duration: still() ? 0 : 120, fill: 'forwards' }))   // 線會經過這些字，先讓開
  } else play(line, [{ opacity: 0 }, { opacity: 1 }], 420, 120)
  await pause(still() || document.hidden ? 0 : 660)   // 線站定了才交出去，換檔程式要畫在同一個位置
  const r = line.getBoundingClientRect()
  try { await post('apply', { x: r.x, y: r.y, width: r.width, asked }) } catch {
    // 沒換成，回到原本的畫面。原因主程式會說
    cover.remove()
    if (from) from.style.visibility = ''
    gone.forEach(a => a.cancel())
    if (card?.matches(':popover-open')) card.hidePopover()
    refresh()
  }
}

/** 剛換完檔打開的：第一眼要和換檔程式畫的一樣。頁面真的有內容了，才跟主程式說開好了 */
export async function arrive() {
  const { arriving } = await refresh() ?? {}
  if (arriving) {
    const [, line] = curtain(arriving.from, arriving.to, arriving.ok ? 1 : 0)   // 一出現就要在那裡，不可以再走一次
    line.classList.toggle('undone', !arriving.ok)
  }
  while (!$('#outlet h1')) await pause(50)
  await Promise.race([new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r))), pause(300)])   // 被蓋住時瀏覽器可能不畫，不能只等它
  send('arrived')
}
function settle() {
  const cover = $('.turning')
  if (cover) cover.animate([{ opacity: 1 }, { opacity: 0 }], { duration: still() ? 0 : 480, easing: EASE, fill: 'forwards' }).finished.finally(() => { cover.remove(); refresh() })
}

// ── 設定頁 ──

const LATER = { game: '打完再更新', live: '直播完再更新', clips: '剪完再更新', join: '匯出完再更新' }
export async function updateRows(row) {
  await refresh()
  if (!now) return null
  const version = spot => row(['霜線 ', h('span', { class: 'num' }, now.version)], null, spot, 'version-now')
  if (now.state === 'dev') return { rows: [version(h('span', { class: 'fresh-now' }, '自己建的版本，不會更新自己'))], dispose() {} }
  const choice = segmented({ label: '自動更新', value: state.updates ?? 'auto', options: [{ value: 'auto', label: '全自動' }, { value: 'ask', label: '提醒我' }, { value: 'off', label: '關' }], onChange: v => set({ updates: v }) })
  const spot = h('div', { class: 'fresh-now' })
  let drawn = '', checked = false
  const say = text => h('span', null, text)
  const draw = s => {
    const key = `${s.state}|${s.to}|${s.busy}|${s.problem}|${checked}`
    if (s.state === 'downloading') spot.querySelector('.track')?.to(s.progress)
    if (key === drawn) return
    drawn = key
    const start = label => h('button', { class: 'btn', type: 'button', disabled: !!s.busy, onClick: e => open(e.currentTarget) }, LATER[s.busy] ?? label)
    const idle = () => s.problem ? say(s.problem) : s.busy === 'game' ? say('打完再檢查') : checked ? say('已經是最新版') : h('button', { class: 'btn quiet', type: 'button', onClick: () => { checked = true; tell({ ...now, state: 'checking' }); post('check').then(tell, refresh) } }, '檢查更新')
    spot.replaceChildren({
      checking: () => say('檢查中'), downloading: () => s.busy === 'game' ? say('打完再下載') : track('', s.to).to(s.progress),
      ready: () => start(`更新到 ${s.to}`), failed: () => start('再試一次'),
    }[s.state]?.() ?? idle())
    play(spot, [{ opacity: 0 }, { opacity: 1 }], 240)
  }
  draw(now)
  listeners.add(draw)
  const forget = onChange(p => { if ('updates' in p) choice.set(p.updates) })
  return {
    rows: [row('自動更新', '有新版會先在背景下載好，等你沒在用的時候自己換。選角和對局中不連網、不下載，也不會重開。', choice, 'updates'), version(spot)],
    dispose: () => { listeners.delete(draw); forget() },
  }
}
