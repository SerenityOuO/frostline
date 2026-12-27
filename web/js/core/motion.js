// 動態原則：只動 transform 與 opacity；同一種手感；使用者關掉動畫時全部直接到位。
export const EASE = 'cubic-bezier(.2,.8,.2,1)'
/** 彈過頭一點點再停下來：頭像、星號這種小東西用 */
export const SPRING = `linear(${Array.from({ length: 41 }, (_, i) => i === 40 ? 1 : (1 - Math.exp(-i / 5.7) * Math.cos(i * .3)).toFixed(3))})`
/** 一條線掃過去：慢慢起步、輕輕停下 */
const [X1, Y1, X2, Y2] = [.45, 0, .2, 1]
export const SWEEP = `cubic-bezier(${X1},${Y1},${X2},${Y2})`
/** 那條線掃到 x（0～1）時，過了全程的多少。東西照這個時間出現，才會剛好是被線帶出來的 */
export function reach(x) {
  const at = (a, b, s) => 3 * (1 - s) ** 2 * s * a + 3 * (1 - s) * s * s * b + s ** 3
  let low = 0, high = 1
  for (let i = 0; i < 20; i++) { const s = (low + high) / 2; if (at(Y1, Y2, s) < x) low = s; else high = s }
  return at(X1, X2, low)
}
const quiet = matchMedia('(prefers-reduced-motion: reduce)')
export const still = () => quiet.matches || document.documentElement.dataset.motion === 'off'

export function play(el, frames, duration = 320, delay = 0, easing = EASE, pseudoElement) {
  if (still() || document.hidden) return null
  return el.animate(frames, { duration, delay, easing, pseudoElement, fill: 'backwards' })
}

/** 全螢幕的對局頁整個放大過（wide.css 的 zoom）：畫面上量到的距離要除以這個，才是它自己的距離 */
export const zoomed = el => el.currentCSSZoom ?? 1
function slide(el, was, now, duration) {
  const dx = (was.left - now.left) / zoomed(el), dy = (was.top - now.top) / zoomed(el)
  if (Math.abs(dx) > .5 || Math.abs(dy) > .5) play(el, [{ transform: `translate(${dx}px, ${dy}px)` }, { transform: 'none' }], duration)
}

// 列表重排：記住舊位置，換好順序後從舊位置滑到新位置。只處理看得到的列。排行表在全螢幕是左右兩半，名次一變會換邊。
export function flip(container, mutate) {
  if (still()) return mutate()
  const seen = r => r.bottom > 0 && r.top < innerHeight
  const before = new Map()
  for (const el of container.children) {
    const r = el.getBoundingClientRect()
    if (seen(r)) before.set(el, r)
  }
  mutate()
  let fresh = 0
  for (const el of container.children) {
    const r = el.getBoundingClientRect(), was = before.get(el)
    if (!seen(r)) continue
    if (was) slide(el, was, r, 420)
    else play(el, [{ opacity: 0, transform: 'translateY(10px)' }, { opacity: 1, transform: 'none' }], 320, Math.min(fresh++, 12) * 14)
  }
}

// 頭像換位置：左右、上下都從舊位置滑到新位置
export function glide(container, mutate) {
  if (still()) return mutate()
  const before = new Map([...container.children].map(el => [el, el.getBoundingClientRect()]))
  mutate()
  let fresh = 0
  for (const el of container.children) {
    const was = before.get(el), r = el.getBoundingClientRect()
    if (!was) play(el, [{ opacity: 0, transform: 'translateY(10px)' }, { opacity: 1, transform: 'none' }], 420, Math.min(fresh++, 12) * 30)
    else slide(el, was, r, 520)
  }
}

// 一排圖示換大小、換位置：只算在這一排裡的位置，整排自己另外在移動也不會打架
export function morph(row, mutate) {
  if (still() || !row.firstChild) return mutate()
  const spots = () => { const o = row.getBoundingClientRect(), z = zoomed(row); return new Map([...row.children].map(el => { const r = el.getBoundingClientRect(); return [el, { x: (r.left - o.left) / z, y: (r.top - o.top) / z, w: r.width / z }] })) }
  const before = spots()
  mutate()
  for (const [el, now] of spots()) {
    const was = before.get(el)
    if (!was) play(el, [{ opacity: 0 }, { opacity: 1 }], 320)
    else if (Math.abs(was.x - now.x) > .5 || Math.abs(was.y - now.y) > .5 || Math.abs(was.w - now.w) > .5) play(el, [{ transformOrigin: '0 0', transform: `translate(${was.x - now.x}px, ${was.y - now.y}px) scale(${was.w / now.w})` }, { transformOrigin: '0 0', transform: 'none' }], 420)
  }
}

// 數字滾動：從目前的值走到新值
const running = new WeakMap()
export function roll(el, to, format, duration = 420) {
  if (to == null) { cancelAnimationFrame(running.get(el)); delete el.dataset.v; el.textContent = format(to); return }
  const from = Number(el.dataset.v ?? to)
  el.dataset.v = to
  cancelAnimationFrame(running.get(el))
  if (still() || from === to || !Number.isFinite(from)) { el.textContent = format(to); return }
  const start = performance.now()
  const step = now => {
    const t = Math.min(1, (now - start) / duration)
    const k = 1 - Math.pow(1 - t, 4)
    el.textContent = format(from + (to - from) * k)
    if (t < 1) running.set(el, requestAnimationFrame(step))
  }
  running.set(el, requestAnimationFrame(step))
}

// 換頁在動的時候整頁蓋著一層，點不到下面的東西。這時候按下去就直接到位，再把這一下交給真正點到的，不用等它播完。
// 從按下去就要記著：放開時常常剛好動完，那時才看就會漏掉這一下。拖到別的地方才放開的不算
const root = document.documentElement
let playing = null, held = null
root.addEventListener('pointerdown', e => { held = playing && e.target === root ? e : null; if (held) playing.skipTransition() })
root.addEventListener('click', async e => {
  if (!held || !e.isTrusted || e.target !== root || Math.hypot(e.clientX - held.clientX, e.clientY - held.clientY) > 8) return
  held = null
  await playing?.finished.catch(() => {})
  document.elementFromPoint(e.clientX, e.clientY)?.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, clientX: e.clientX, clientY: e.clientY, detail: 1 }))
})

// 換頁：讓被點的頭像直接長成下一頁的主角，基準線滑到新位置。
// home：返回時主角要縮回新的這一頁的哪裡，換好頁才問。
// 回傳的 rest(毫秒)：過這麼久就當作動完了，後面還要接著動的時候用
let turns = 0
export async function transition(update, shared, home) {
  if (!document.startViewTransition || still() || document.hidden) return update()
  const name = el => el.dataset.shared ?? 'portrait', mine = ++turns
  // 沒有東西要飛過去的，換快一點（base.css）：按了選單就是要看到那一頁
  if (shared || document.querySelector('#outlet [style*="view-transition-name"]')) delete root.dataset.plain
  else root.dataset.plain = ''
  if (shared) shared.style.viewTransitionName = name(shared)
  let nest = null
  const vt = playing = document.startViewTransition(async () => {
    if (shared) shared.style.viewTransitionName = ''
    await update()
    nest = home?.()
    if (nest) { nest.style.viewTransitionName = name(nest); root.dataset.back = ''; delete root.dataset.plain }
  })
  vt.ready.catch(() => {})
  const done = vt.finished.catch(() => {}).then(() => { if (playing === vt) playing = null; if (mine === turns) delete root.dataset.plain; if (nest) { nest.style.viewTransitionName = ''; delete root.dataset.back } })
  await vt.updateCallbackDone
  return { rest: ms => new Promise(go => setTimeout(go, ms)).then(() => { vt.skipTransition(); return done }) }
}
