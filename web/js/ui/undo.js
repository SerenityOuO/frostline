// 剛刪掉的，幾秒內可以還原：下面浮出一條，底下的線走完就收起來。滑鼠停在上面時線不走，換頁也還在。Ctrl Z 一樣。
import { h } from '../core/dom.js'
import { play, still } from '../core/motion.js'

const LONG = 8e3, MOST = 5e4   // 主程式只留一分鐘，停在上面不走也不能超過它
let now = null

/** back：真的去還原，做不到就丟原因 */
export function undo(text, back) {
  now?.close()
  const say = h('strong', null, text), line = h('i', { 'aria-hidden': 'true' })
  const button = h('button', { class: 'btn', type: 'button', onClick: act }, '還原')
  const bar = h('div', { class: 'undo', role: 'status' }, say, button, line)
  let left = LONG, since = 0, timer = 0, run = null
  const go = () => { since = performance.now(); timer = setTimeout(close, left); run?.play() }
  const hold = () => { clearTimeout(timer); left -= performance.now() - since; run?.pause() }
  const keys = e => {
    if (!e.ctrlKey || e.shiftKey || e.altKey || e.key.toLowerCase() !== 'z' || button.disabled || e.target.closest?.('input[type="search"], dialog')) return
    e.preventDefault(); act()
  }
  const most = setTimeout(close, MOST), me = now = { close }

  document.body.append(bar)
  play(bar, [{ opacity: 0, transform: 'translateY(26px) scale(.96)' }, { opacity: 1, transform: 'none' }], 520)
  if (!still()) run = line.animate([{ transform: 'none' }, { transform: 'scaleX(0)' }], { duration: LONG, fill: 'forwards' })
  go()
  bar.addEventListener('pointerenter', hold)
  bar.addEventListener('pointerleave', go)
  addEventListener('keydown', keys)

  function quiet() { bar.removeEventListener('pointerenter', hold); bar.removeEventListener('pointerleave', go); removeEventListener('keydown', keys); clearTimeout(timer) }
  function close() {
    if (now === me) now = null
    quiet(); clearTimeout(most)
    const away = play(bar, [{ opacity: 1, transform: 'none' }, { opacity: 0, transform: 'translateY(18px) scale(.97)' }], 220)
    const gone = () => bar.remove()
    away ? away.finished.then(gone, gone) : gone()
  }
  async function act() {
    button.disabled = true
    quiet(); run?.pause()
    try { await back(); close() } catch (e) {
      say.textContent = e.message
      button.remove(); line.remove()
      timer = setTimeout(close, 3500)
    }
  }
}
