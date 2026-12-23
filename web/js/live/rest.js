// 沒在打的時候：我的隱藏分和走勢。打完之後旁邊多一個這場加減幾分。
import { h } from '../core/dom.js'
import { api } from '../core/data.js'
import { link } from '../core/router.js'
import { hear } from '../core/host.js'
import { roll } from '../core/motion.js'
import { MIDDLE, onTrial, scoreLine, strip, trialTag } from '../ui/rated.js'
import { tellMatch } from '../pages/rating.js'
import { mark } from './crowd.js'

const JUST = 90 * 60e3   // 一場從開始到看見結果不會超過這麼久，再久就是更早以前的那一場

export function rest(champions, onResult) {
  const title = link(h('a'), '/rating'), trial = trialTag(), total = h('b'), move = h('span'), trend = h('div')
  const el = h('section', { class: 'rest', id: 'rest', hidden: true }, h('header', null, h('h2', null, title), trial), h('div', { class: 'rest-now num' }, total, move), trend)
  let data = null, drawn = null, asked = false, wanted = false, played = 0

  async function load() {
    asked = true
    data = await api('rating/overview').catch(() => null)
    draw()
  }
  function draw() {
    const me = data?.me, r = me?.player.rating, last = justPlayed(), gap = last ? last.to - last.from : 0
    el.hidden = !wanted || !me
    if (me && data !== drawn) {   // 客戶端的狀態一直在變，分數沒變就不重畫
      drawn = data
      title.textContent = r ? '你的隱藏分' : '你的最近勝率'
      trial.hidden = !r || !onTrial(data.check)
      if (r) { total.dataset.v ??= MIDDLE; roll(total, r.score, v => String(Math.round(v)), 700) } else { delete total.dataset.v; total.textContent = mark(me.player) }
      trend.replaceChildren(r && me.history.length > 1 ? scoreLine(me.history, tellMatch(champions)) : strip(me.player.record?.recent ?? []))
    }
    move.textContent = gap ? `${gap > 0 ? '+' : '−'}${Math.abs(gap)}` : ''
    move.className = gap < 0 ? 'down' : 'up'
    onResult(last)
  }
  // 剛打完的那一場：贏或輸、分數從多少變多少。紀錄還沒抓到就先不講；連打時最後一筆是上一場，用英雄認
  function justPlayed() {
    const [before, now] = (data?.me?.history ?? []).slice(-2)
    return now?.championId === played && Date.now() - now.at < JUST ? { win: now.win, from: Math.round(before.score), to: Math.round(now.score) } : null
  }
  el.update = (show, champion) => {
    wanted = show
    played = champion || -1
    if (show && !asked) load(); else draw()
  }
  el.dispose = hear('rating', load)
  return el
}
