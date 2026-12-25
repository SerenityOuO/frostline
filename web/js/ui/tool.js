// 自動剪片要靠 ffmpeg。沒有的人按一下，霜線自己下載好；裝過的人不會看到這個。
import { h } from '../core/dom.js'
import { hear } from '../core/host.js'
import { flip, play } from '../core/motion.js'
import { post } from './clips.js'
import { track } from './update.js'

/** 缺 ffmpeg 時的那一列，裝好了自己收起來。now：還缺的話是 { size, part, problem, waits }，不缺是 null。wrap：把按鈕包成一列 */
export function toolRow(now, wrap) {
  const spot = h('div', { class: 'fresh-now', role: 'status' }), box = wrap(spot)
  let drawn = '', line = null
  const ask = () => { box.show({ ...now, part: 0, problem: null }); post('tool', {}).catch(e => box.show({ ...now, part: null, problem: e.message })) }
  const button = label => h('button', { class: 'btn', type: 'button', onClick: ask }, label)
  box.show = next => {
    const was = now
    now = next
    if (!next && !was) return
    const key = !next ? 'done' : next.part != null ? 'part' : next.waits ? 'waits' : `ask ${next.problem ?? ''}`
    if (key !== drawn) {
      drawn = key
      line = key === 'part' ? track('', '') : null
      spot.replaceChildren(...(!next ? [h('span', null, '裝好了')] : line ? [line] : next.waits ? [h('span', null, '打完會自己接著下載')] : next.problem ? [h('span', null, next.problem), button('再試一次')] : [button(`下載 ${next.size} MB`)]))
      play(spot, [{ opacity: 0 }, { opacity: 1 }], 240)
    }
    if (line) { line.to(next.part); line.querySelector('.will').textContent = next.part < 1 ? `${Math.floor(next.part * 100)}%` : '快好了' }
    if (next) box.hidden = false
    else setTimeout(() => { if (!now && !box.hidden) flip(box.parentElement ?? box, () => { box.hidden = true }) }, 1600)
  }
  box.hidden = !now
  if (now) { const first = now; now = null; box.show(first) }
  box.dispose = hear('tool', ({ tool }) => { if (!box.hidden || tool) box.show(tool) })
  return box
}
