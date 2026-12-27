// 分帳號以前記的戰績，連客戶端也不知道是誰打的，才在這裡問一次。平常整塊不出現。
import { arrange, h } from '../core/dom.js'
import { api } from '../core/data.js'
import { flip } from '../core/motion.js'
import { when } from '../core/format.js'
import { face, said, time } from './games.js'
import { undo } from './undo.js'

/** changed(整份戰績)：回答了，主程式回來最新的 */
export function whose(champions, changed) {
  const say = h('strong'), nodes = new Map(), list = h('div', { class: 'wipe-list' })
  const buttons = h('div', { class: 'whose-all' }, h('button', { class: 'btn', type: 'button', onClick: () => answer('mine', unsure) }, '都是這個帳號'), h('button', { class: 'btn quiet', type: 'button', onClick: () => answer('other', unsure) }, '都不是'))
  const each = h('details', { class: 'fold others' }, h('summary', null, '一場一場選'), list)
  const el = h('section', { class: 'whose', role: 'status', hidden: true }, h('div', { class: 'whose-ask' }, say, buttons), each)
  let unsure = []

  const name = g => champions[g.champion]?.name ?? '這一場'
  const post = async (what, some) => changed(await api(`games/${what}`, { method: 'POST', body: JSON.stringify({ ids: some.map(g => g.id) }) }))
  async function answer(what, some) {
    try { await post(what, some) } catch { return }
    undo(`${some.length > 1 ? `${some.length} 場` : name(some[0])}${what === 'mine' ? '算進這個帳號了' : '不算這個帳號的'}`, () => post('unsure', some))
  }
  const line = g => {
    const about = `${name(g)}，${when(g.at)} ${time(g.at)}`
    return h('div', { class: 'wipe-row', data: { result: g.result ?? '' } }, h('span', { class: 'ico' }, face(champions, g.champion, 30)), h('span', { class: 'wipe-name' }, name(g)), h('b', null, said(g)), h('span', { class: 'num' }, `${when(g.at)} ${time(g.at)}`),
      h('span', { class: 'whose-one' }, h('button', { class: 'textlink', type: 'button', 'aria-label': `${about}，是這個帳號`, onClick: () => answer('mine', [g]) }, '是'), h('button', { class: 'textlink', type: 'button', 'aria-label': `${about}，不是這個帳號`, onClick: () => answer('other', [g]) }, '不是')))
  }
  el.update = ({ unsure: some = [], asking = 0 }) => {
    unsure = some
    el.hidden = !some.length && !asking
    buttons.hidden = !some.length
    each.hidden = some.length < 2   // 只有一場，上面兩顆就夠了
    say.textContent = some.length ? `有 ${some.length} 場認不出是哪個帳號打的` : `還有 ${asking} 場在認是哪個帳號打的，登入英雄聯盟就會自己認好`
    if (some.length === 1) say.textContent += `：${name(some[0])}，${when(some[0].at)} ${time(some[0].at)}`
    for (const g of some) if (!nodes.has(g.id)) nodes.set(g.id, line(g))
    flip(list, () => arrange(list, some.map(g => nodes.get(g.id))))
    const [all, no] = buttons.children
    all.textContent = some.length > 1 ? '都是這個帳號' : '是這個帳號'; no.textContent = some.length > 1 ? '都不是' : '不是'
  }
  return el
}
