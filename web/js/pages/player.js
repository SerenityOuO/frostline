// 一位玩家：推估分、走勢、跟他有關的對戰紀錄。
import { h } from '../core/dom.js'
import { api, res } from '../core/data.js'
import { back, backLabel } from '../core/router.js'
import { section } from '../ui/controls.js'
import { augIcon, champIcon } from '../ui/things.js'
import { onTrial, standing, trialTag } from '../ui/rated.js'
import { tellMatch } from './rating.js'
import { when } from '../core/format.js'

export default async function player({ key }) {
  const [champions, augments, d, all] = await Promise.all([res('champions'), res('augments'), api(`rating/player/${encodeURIComponent(key)}`).catch(e => { if (e.status === 404) return null; throw e }), api('rating/overview').catch(() => null)])
  const leave = h('button', { class: 'btn quiet', type: 'button', onClick: back }, backLabel())
  if (!d) return { el: h('div', { class: 'page' }, leave, h('h1', null, '沒有這位玩家的紀錄'), h('p', { class: 'lede' }, '只看得到跟你同場過、而且沒有隱藏名字的人。')), title: '玩家' }
  const p = d.player
  const scored = d.matches.filter(m => m.score != null).map(m => ({ ...m, error: p.rating?.error ?? 0 })).reverse()
  const row = m => h('div', { class: 'game-row' },
    h('i', { class: `result ${m.win ? 'w' : 'l'}` }), h('span', { class: 'game-end' }, m.win ? '贏' : '輸'),
    champions[m.championId] ? champIcon(champions, m.championId, 36) : h('span', { class: 'ico missing' }, '？'),
    h('span', { class: 'duel-name' }, h('span', null, champions[m.championId]?.name || '未知英雄'), h('small', { class: 'num' }, `${m.kills} / ${m.deaths} / ${m.assists}`)),
    h('span', { class: 'game-augs' }, m.augments.filter(a => augments[a]).map(a => augIcon(augments, a, 28))),
    h('span', { class: 'num' }, m.score == null ? '' : String(Math.round(m.score))),
    h('small', { class: 'num' }, `${when(m.at)}　打了 ${Math.round(m.duration / 60)} 分鐘`))
  return {
    title: p.name || '玩家',
    el: h('div', { class: 'page rating' }, leave,
      h('h1', { class: 'player-name' }, p.name || '玩家', p.tag ? h('small', { class: 'num' }, `#${p.tag}`) : null, p.rating && onTrial(all?.check) ? trialTag() : null),
      h('p', { class: 'lede' }, p.me ? '這是你自己。' : `你們同場過 ${p.seen} 次，最近一次是 ${when(p.lastSeen)}。`),
      standing(p, scored, tellMatch(champions)),
      d.matches.length ? section('games', '存下來的對戰', h('small', null, `${d.matches.length} 場`), h('div', { class: 'game-list' }, d.matches.map(row))) : null),
  }
}
