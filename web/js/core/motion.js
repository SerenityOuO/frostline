// 動態原則：只動 transform 與 opacity；同一種手感；使用者關掉動畫時全部直接到位。
export const EASE = 'cubic-bezier(.2,.8,.2,1)'
const quiet = matchMedia('(prefers-reduced-motion: reduce)')
export const still = () => quiet.matches || document.documentElement.dataset.motion === 'off'

export function play(el, frames, duration = 320, delay = 0) {
  if (still() || document.hidden) return null
  return el.animate(frames, { duration, delay, easing: EASE, fill: 'backwards' })
}

// 列表重排：記住舊位置，換好順序後從舊位置滑到新位置。只處理看得到的列。
export function flip(container, mutate) {
  if (still()) return mutate()
  const top = 0, bottom = innerHeight
  const before = new Map()
  for (const el of container.children) {
    const r = el.getBoundingClientRect()
    if (r.bottom > top && r.top < bottom) before.set(el, r.top)
  }
  mutate()
  let fresh = 0
  for (const el of container.children) {
    const r = el.getBoundingClientRect()
    if (r.top >= bottom) break
    if (r.bottom <= top) continue
    if (before.has(el)) {
      const dy = before.get(el) - r.top
      if (Math.abs(dy) > .5) play(el, [{ transform: `translateY(${dy}px)` }, { transform: 'none' }], 420)
    } else play(el, [{ opacity: 0, transform: 'translateY(10px)' }, { opacity: 1, transform: 'none' }], 320, Math.min(fresh++, 12) * 14)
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
    else if (Math.abs(was.left - r.left) > .5 || Math.abs(was.top - r.top) > .5) play(el, [{ transform: `translate(${was.left - r.left}px, ${was.top - r.top}px)` }, { transform: 'none' }], 520)
  }
}

// 一排圖示換大小、換位置：只算在這一排裡的位置，整排自己另外在移動也不會打架
export function morph(row, mutate) {
  if (still() || !row.firstChild) return mutate()
  const spots = () => { const o = row.getBoundingClientRect(); return new Map([...row.children].map(el => { const r = el.getBoundingClientRect(); return [el, { x: r.left - o.left, y: r.top - o.top, w: r.width }] })) }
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

// 換頁：讓被點的頭像直接長成下一頁的主角，基準線滑到新位置
export async function transition(update, shared) {
  if (!document.startViewTransition || still() || document.hidden) return update()
  if (shared) shared.style.viewTransitionName = 'portrait'
  const vt = document.startViewTransition(async () => {
    if (shared) shared.style.viewTransitionName = ''
    await update()
  })
  vt.ready.catch(() => {})
  await vt.updateCallbackDone
}
