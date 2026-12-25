// 按住滑鼠拖一個框，碰到的一次全部選起來。從哪裡開始拖都可以，從影片上開始也行；沒拖遠的照樣是點一下。
// 拖到上下緣會自己捲過去；拖到一半按 Esc 就當作沒拖過。
import { h } from '../core/dom.js'
import { play } from '../core/motion.js'

const FAR = 6                 // 拖超過幾 px 才算在框
const EDGE = 60, FAST = 1.4   // 離上下緣多近開始捲、最快每毫秒捲幾 px

/**
 * @param page  框畫在這一頁裡
 * @param items 現在有哪些可以選
 * @param begin 開始框了
 * @param touch 框到的不一樣了：現在碰到的那些，照畫面上的順序。取消時是空的
 * @param tap   沒有拖，只在按鈕以外的地方點了一下：點到的是什麼
 * @returns 離開這一頁時叫，不再聽滑鼠
 */
export function marquee(page, { items, begin, touch, tap }) {
  const out = document.querySelector('#outlet')
  let stop = null

  function press(e) {
    if (e.button || e.pointerType === 'touch' || stop || !page.isConnected || e.target.closest('button, input, dialog, .clip-picked') || e.clientX >= out.getBoundingClientRect().left + out.clientWidth) return   // 最後一個是捲軸
    const at = { x: e.clientX, y: e.clientY }, origin = page.getBoundingClientRect(), from = { x: at.x - origin.left, y: at.y - origin.top }   // 起點跟著頁面捲
    let frame = null, seen = null, key = '', loop = 0, last = 0, owed = 0

    const move = m => {
      at.x = m.clientX; at.y = m.clientY
      if (frame || Math.hypot(at.x - e.clientX, at.y - e.clientY) < FAR) return
      frame = h('i', { class: 'marquee', 'aria-hidden': 'true' })
      page.append(frame); page.classList.add('framing')
      out.setPointerCapture?.(e.pointerId); out.focus({ preventScroll: true })
      begin()
      draw(last = performance.now())
    }
    // 每一格看一次就好，滑鼠一秒會回報幾百次
    function draw(time) {
      const passed = Math.min(50, time - last)
      last = time
      cancelAnimationFrame(loop)   // 放開時會自己多看一次，本來排好的那一格要拿掉，不然永遠停不下來
      loop = requestAnimationFrame(draw)
      const r = out.getBoundingClientRect(), pad = getComputedStyle(out), left = r.left + parseFloat(pad.paddingLeft), top = r.top + parseFloat(pad.paddingTop), right = r.left + out.clientWidth, bottom = r.top + out.clientHeight
      const start = page.getBoundingClientRect().top + from.y, up = top + EDGE - at.y, down = at.y - bottom + EDGE
      const push = up > 0 && at.y < start ? -up : down > 0 && at.y > start ? down : 0   // 從邊邊開始、往回拖的不捲
      owed = push ? owed + Math.max(-1, Math.min(1, push / EDGE)) * FAST * passed : 0   // 看過了多久，不看第幾格：螢幕更新快的才不會捲得比較快
      const whole = Math.trunc(owed)
      if (whole) { owed -= whole; out.scrollTop += whole }

      const now = page.getBoundingClientRect(), x = Math.min(right, Math.max(left, at.x)) - now.left, y = Math.min(bottom, Math.max(top, at.y)) - now.top
      const box = { left: Math.min(x, from.x), top: Math.min(y, from.y), right: Math.max(x, from.x), bottom: Math.max(y, from.y) }, spot = Object.values(box).map(Math.round).join()
      if (spot === seen) return
      seen = spot
      Object.assign(frame.style, { transform: `translate(${box.left}px, ${box.top}px)`, width: `${box.right - box.left}px`, height: `${box.bottom - box.top}px` })
      const hit = [...items()].filter(el => { const b = el.getBoundingClientRect(); return b.left - now.left < box.right && b.right - now.left > box.left && b.top - now.top < box.bottom && b.bottom - now.top > box.top })
      const next = hit.map(el => el.dataset.id).join('\n')
      if (next !== key) { key = next; touch(hit) }
    }
    const done = u => {
      if (u.type === 'pointerup') { at.x = u.clientX; at.y = u.clientY }
      if (frame) draw(performance.now())   // 甩很快就放開的，最後那一段還沒看過
      const tapped = !frame && u.type === 'pointerup'
      end({ up: u.type !== 'blur' })
      if (tapped) tap?.(e.target)
    }
    const keys = k => {
      if (!frame) return
      if (k.key === 'Escape') { k.preventDefault(); k.stopPropagation(); end({ keep: false }) } else if (k.key === 'Delete') end()   // 框著直接按 Del 也行
    }
    /** up：滑鼠已經放開了 */
    function end({ keep = true, up = false } = {}) {
      stop = null
      cancelAnimationFrame(loop)
      removeEventListener('pointermove', move); removeEventListener('pointerup', done); removeEventListener('pointercancel', done); removeEventListener('blur', done); removeEventListener('keydown', keys, true)
      if (!frame) return
      if (out.hasPointerCapture?.(e.pointerId)) out.releasePointerCapture(e.pointerId)
      page.classList.remove('framing')
      if (!keep && key) touch([])
      const old = frame, fade = play(old, [{ opacity: 1 }, { opacity: 0 }], 200), gone = () => old.remove()
      fade ? fade.finished.then(gone, gone) : gone()
      // 拖完放開的那一下不算點。按鍵盤結束的，要等到滑鼠真的放開
      const swallow = c => { c.preventDefault(); c.stopPropagation() }, off = () => removeEventListener('click', swallow, true), soon = () => setTimeout(off, 0)
      addEventListener('click', swallow, true)
      if (up) soon()
      else { addEventListener('pointerup', soon, { capture: true, once: true }); addEventListener('pointerdown', off, { capture: true, once: true }) }
    }
    stop = end
    addEventListener('pointermove', move); addEventListener('pointerup', done); addEventListener('pointercancel', done); addEventListener('blur', done); addEventListener('keydown', keys, true)
  }

  out.addEventListener('pointerdown', press)
  return () => { stop?.(); out.removeEventListener('pointerdown', press) }
}
