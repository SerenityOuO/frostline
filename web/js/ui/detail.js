// 海克斯與裝備詳情共用的開頭：圖示、名稱、數字，右邊是遊戲說明。
import { h, img } from '../core/dom.js'
import { back, backLabel } from '../core/router.js'
import { rich } from './tooltip.js'

export const fact = (label, value, sub, cls) => h('div', { class: 'fact' }, h('span', null, label), h('b', { class: 'num' }, value), h('small', { class: `num ${cls || ''}` }, sub))

export function detailHead({ icon, frame, name, sub, main, facts, blocks }) {
  const pic = img(icon, 76)
  pic.style.viewTransitionName = 'portrait'
  pic.loading = 'eager'
  return h('header', { class: 'detail' },
    h('button', { class: 'btn quiet', type: 'button', onClick: back }, backLabel()),
    h('div', { class: 'detail-grid' },
      h('div', null,
        h('div', { class: 'who' }, frame ? h('span', { class: `aug big ${frame}` }, pic) : pic, h('div', null, h('h1', null, name), sub ? h('p', null, sub) : null)),
        h('div', { class: 'facts' }, main, facts)),
      blocks?.length ? h('div', { class: 'says' }, rich(blocks)) : null))
}
