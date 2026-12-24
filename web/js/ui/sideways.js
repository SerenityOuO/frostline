// 橫的一排放不下時：滾輪左右捲、按住拖著走，還有東西的那一側淡出去。觸控螢幕本來就能滑，不用管
import { still } from '../core/motion.js'

/** 回傳「重新看兩側還有沒有東西」，換了內容要叫一次 */
export function sideways(el) {
  let goal = null
  const room = () => el.scrollWidth - el.clientWidth
  const edges = () => { el.classList.toggle('more-left', el.scrollLeft > 1); el.classList.toggle('more-right', el.scrollLeft < room() - 1) }
  el.classList.add('sideways')
  el.addEventListener('scroll', edges, { passive: true })
  el.addEventListener('scrollend', () => { goal = null })
  new ResizeObserver(edges).observe(el)

  el.addEventListener('wheel', e => {
    if (e.ctrlKey || Math.abs(e.deltaX) > Math.abs(e.deltaY)) return   // 觸控板橫著滑，瀏覽器自己會捲
    const from = goal ?? el.scrollLeft, to = Math.min(room(), Math.max(0, from + e.deltaY * (e.deltaMode === 1 ? 40 : 1)))
    if (Math.abs(to - from) < 1 && goal === null) return   // 到底了，讓整頁接著捲
    e.preventDefault()
    goal = to
    el.scrollTo({ left: to, behavior: still() ? 'instant' : 'smooth' })
  }, { passive: false })

  el.addEventListener('pointerdown', e => {
    if (e.button || e.pointerType === 'touch' || room() < 1) return
    const begun = el.scrollLeft
    let moved = false
    const slide = m => {
      if (!moved && Math.abs(m.clientX - e.clientX) < 6) return
      if (!moved) { moved = true; goal = null; el.setPointerCapture?.(e.pointerId); el.classList.add('held') }
      el.scrollTo({ left: begun - (m.clientX - e.clientX), behavior: 'instant' })
    }
    const drop = () => {
      removeEventListener('pointermove', slide); removeEventListener('pointerup', drop); removeEventListener('pointercancel', drop)
      el.classList.remove('held')
      if (!moved) return
      // 拖完放開不算按下去
      const stop = c => { c.preventDefault(); c.stopPropagation() }
      addEventListener('click', stop, { capture: true, once: true })
      setTimeout(() => removeEventListener('click', stop, { capture: true }), 0)
    }
    addEventListener('pointermove', slide); addEventListener('pointerup', drop); addEventListener('pointercancel', drop)
  })
  return edges
}
