// 省資源：放著不動時，沒有東西一直在動；模糊只在後面真的有東西經過的地方做
import { test } from 'node:test'
import assert from 'node:assert/strict'
import { view, errors, js, until, size, open } from './edge.mjs'

const PAGES = [['#/live', '.live'], ['#/games', '.page'], ['#/career', '.page'], ['#/feats', '.page'], ['#/mine/157', '.page'], ['#/videos', '.page'], ['#/', '.mini'], ['#/champions', '.rt-row'], ['#/champions/157', '.splash'], ['#/augments', '.rt-row'], ['#/items', '.page'], ['#/odds', '.page'], ['#/maps', '.page'], ['#/oddities', '.page'], ['#/settings', '#set-font']]
const frosted = selector => js(`getComputedStyle(document.querySelector(${JSON.stringify(selector)})).backdropFilter !== 'none'`)

test('每一頁都沒有永遠停不下來的動畫：視窗放著不動，就不用一直重畫', async () => {
  view.live = 'live_cards'
  for (const width of [460, 1240]) for (const [path, ready] of PAGES) {
    await size(width)
    await open(path, ready, { motion: 'on' })
    assert.deepEqual(await js(`document.getAnimations().filter(a => a.effect.getComputedTiming().endTime === Infinity).map(a => a.effect.target?.className || a.animationName)`), [], `${width} 寬的 ${path}`)
  }
})

test('左邊選單只有後面有英雄的圖才做模糊，標題列一直都是玻璃', async () => {
  view.live = 'live'
  await size(1240)
  for (const [path, ready, want] of [['#/champions', '.rt-row', false], ['#/champions/157', '.splash', true], ['#/settings', '#set-font', false], ['#/live', '.art', true]]) {
    await open(path, ready)
    assert.deepEqual([await frosted('.nav'), await frosted('.titlebar')], [want, true], path)
  }
})

test('整輪下來頁面沒有出錯', () => assert.deepEqual(errors, []))
