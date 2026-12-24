import { h, img } from '../core/dom.js'
import { stats, res } from '../core/data.js'
import { link } from '../core/router.js'
import { pageHead, segmented } from '../ui/controls.js'
import { play } from '../core/motion.js'
import { pct, delta, int } from '../core/format.js'
import { tooltip } from '../ui/tooltip.js'

// 每份榜單：[資料名稱, 標題, 說明, 怎麼讀出 [排序值, 顯示文字, 補充]]
const win = r => [r.winRate, `${pct(r.winRate)}%`], gap = r => [Math.abs(r.delta), delta(r.delta)]
const GROUPS = {
  英雄: [
    ['hiddenGems', '被低估的', '沒什麼人選，勝率卻過半', win],
    ['popularTraps', '熱門陷阱', '大家都愛選，結果一直輸', win],
    ['damageKings', '最會打', '每場對英雄傷害', r => [r.damageToChampions, int(r.damageToChampions)]],
    ['tankKings', '最能扛', '每場承受加上減免的傷害', r => [r.durability, int(r.durability)]],
    ['battleMedics', '最會救', '每場給隊友的治療與護盾', r => [r.allySustain, int(r.allySustain)]],
    ['towerBreakers', '最會拆', '每場對防禦塔傷害', r => [r.turretDamage, int(r.turretDamage)]],
    ['multikillMagnets', '多殺機器', '每場多殺次數', r => [r.multikills, r.multikills.toFixed(1)]]],
  局勢: [
    ['sideSensitive', '挑邊站', '藍方和紅方勝率差最多', r => [Math.abs(r.delta), delta(r.delta), `藍 ${pct(r.blueWinRate)}　紅 ${pct(r.redWinRate)}`]],
    ['mapSpecialists', '挑地圖', '換到這張地圖就變強', gap],
    ['shortGameSpecialists', '速戰速決', '打得短的時候特別會贏', gap],
    ['longGameSpecialists', '越拖越強', '打得久的時候特別會贏', gap]],
  搭配: [
    ['bestDuos', '最合的兩人', '同隊時比預期多贏多少', gap],
    ['worstDuos', '最不合的兩人', '同隊時比預期少贏多少', gap],
    ['strongestCounters', '剋星', '左邊遇到右邊特別會贏', gap],
    ['augmentSoulmates', '天生一對的海克斯', '一起拿比分開拿多贏多少。樣本很少，看看就好', gap]],
}

export default async function oddities() {
  const [d, champions, augments, maps] = await Promise.all([stats('fun-stats'), res('champions'), res('augments'), res('maps')])
  const parts = r => r.augmentIds
    ? r.augmentIds.map(i => [augments[i], `/augments/${i}`])
    : (r.championIds || (r.winnerChampionId ? [r.winnerChampionId, r.loserChampionId] : [r.championId])).map(i => [champions[i], `/champions/${i}`])
  const pic = ([o, path], size) => { const p = img(o.icon, size); return link(h('a', { class: o.rarity ? `aug ${o.rarity}` : 'ico', 'aria-label': o.name }, p), path, p) }
  const names = r => parts(r).map(p => p[0].name).join(r.winnerChampionId ? ' 剋 ' : ' 與 ')

  const board = ([key, title, note, read]) => {
    const rows = (d[key]?.rows || []).filter(r => parts(r).every(p => p[0]))
    if (!rows.length) return null
    const vals = rows.map(r => read(r)[0]), max = Math.max(...vals), min = Math.min(...vals) * .9
    const sub = r => read(r)[2] ?? (r.mapVariantId ? maps[r.mapVariantId]?.name : null)
    const [first, ...rest] = rows
    return h('section', { class: 'board' }, tooltip(h('h2', { tabindex: '0' }, title), () => h('p', null, note)),
      h('div', { class: 'crown' },
        h('span', { class: 'board-faces' }, parts(first).map(p => pic(p, 52))),
        h('div', null, h('strong', null, names(first)), sub(first) ? h('small', null, sub(first)) : null),
        h('b', { class: 'num' }, read(first)[1])),
      rest.map(r => h('div', { class: 'runner', title: sub(r) },
        h('span', { class: 'board-faces' }, parts(r).map(p => pic(p, 26))),
        h('span', null, names(r), sub(r) ? h('small', null, `　${sub(r)}`) : null),
        h('b', { class: 'num' }, read(r)[1]),
        h('i', { 'aria-hidden': 'true', style: { transform: `scaleX(${((read(r)[0] - min) / (max - min || 1)).toFixed(3)})` } }))))
  }
  const grid = h('div', { class: 'boards' })
  const show = g => {
    grid.replaceChildren(...GROUPS[g].map(board).filter(Boolean))
    ;[...grid.children].forEach((n, i) => play(n, [{ opacity: 0, transform: 'translateY(12px)' }, { opacity: 1, transform: 'none' }], 420, i * 40))
  }
  show('英雄')
  const el = h('div', { class: 'page' },
    pageHead('趣味', segmented({ label: '榜單分類', value: '英雄', options: Object.keys(GROUPS).map(k => ({ value: k, label: k })), onChange: show })),
    grid)
  return { el }
}
