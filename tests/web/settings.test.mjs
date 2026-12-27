// 設定頁：上面一排分類，一次只看一類；主開關關著，細項收起來
import { test } from 'node:test'
import assert from 'node:assert/strict'
import { click, errors, fits, js, open, press, saved, size, type, until, view, wait } from './edge.mjs'

const TABS = { pick: '選角', game: '對局中', clips: '影片', tools: '直播與 ID', look: '外觀', data: '資料', app: '程式' }
const ROWS = {
  pick: ['autoAccept', 'overlaySelect', 'fitMine', 'fitMates'], game: ['overlayAugments', 'augmentStyle', 'tierNames', 'foeDamage', 'writeBuilds'],
  clips: ['clips', 'clipStreak', 'clipHeight', 'clipSounds', 'clipFolder', 'clipLimit'], tools: ['live', 'sounds', 'convertId', 'idTwoLines'], look: ['theme', 'font', 'zoom', 'motion'],
  data: ['version', 'bracket', 'renew'], app: ['startWithWindows', 'sleepInGame', 'updates', 'version-now', 'report', 'games'],
}
const ON = { overlayAugments: true, clips: true, convertId: true }
const text = s => js(`document.querySelector('${s}').innerText`)
const blocks = () => js(`[...document.querySelectorAll('.settings .block')].filter(e => e.checkVisibility()).map(e => e.id)`)
const rows = () => js(`[...document.querySelectorAll('.set-row')].filter(e => e.checkVisibility()).map(e => e.id.slice(4))`)
const seen = id => js(`document.querySelector('#set-${id}').checkVisibility()`)
const cast = { running: false, sounds: [{ name: 'League of Legends', process: 0, only: false, label: 'LOL 遊戲', on: true }] }

test('七類各看各的，每一項都在、只出現一次', async () => {
  view.give.broadcast = cast
  await open('#/settings', '.set-row', ON)
  assert.deepEqual(await js(`[...document.querySelectorAll('.tabs [role=tab]')].map(e => e.textContent)`), Object.values(TABS))
  for (const id of Object.keys(TABS)) {
    await click(`#tab-${id}`)
    assert.deepEqual([await blocks(), await rows(), await text('.tabs [aria-selected=true]')], [[id], ROWS[id], TABS[id]])
  }
})

test('主開關關掉，細項收起來；打開又出現', async () => {
  await open('#/settings', '#set-overlayAugments', ON)
  await click('#set-overlayAugments input')
  await until(`!document.querySelector('#set-augmentStyle').checkVisibility()`, '收起來')
  await click('#set-overlayAugments input')
  await until(`document.querySelector('#set-augmentStyle').checkVisibility()`, '又出現')
  assert.deepEqual(saved, [{ overlayAugments: false }, { overlayAugments: true }])
  await open('#/settings', '#clips')
  assert.deepEqual(await rows(), ['clips', 'clipFolder', 'clipLimit'], '關著也還能管之前的影片')
})

test('搜尋收著的細項：直接到那一類、看得到那一項，返回是原本那一頁', async () => {
  await open('#/champions', '.rt-row')
  await click('.find')
  await until(`!!document.querySelector('.finder[open]')`, '搜尋')
  await type('#q', '幾連殺')
  await click('.find-row')
  await until(`document.querySelector('#set-clipStreak')?.checkVisibility()`, '看得到幾連殺')
  assert.deepEqual([await blocks(), await seen('clipHeight')], [['clips'], true])
  await js('history.back()')
  await until(`!!document.querySelector('.rt-row')`, '回到原本那一頁')
})

test('換了分段整頁會重畫：還在「資料」', async () => {
  await open('#/settings', '#set-bracket')
  await js(`document.querySelector('.settings').dataset.old = ''`)
  await click('#set-bracket label:last-of-type')
  await until(`!!document.querySelector('.settings:not([data-old])')`, '重畫')
  assert.deepEqual(await blocks(), ['data'])
})

test('方向鍵換分類，頭尾相接；白線停在那一格下面', async () => {
  await open('#/settings', '.set-row')
  await js(`document.querySelector('#tab-pick').focus()`)
  const under = `(() => { const [m, t] = ['.tab-mark', '[aria-selected=true]'].map(s => document.querySelector(s).getBoundingClientRect()); return Math.abs(m.left - t.left) < 1 && Math.abs(m.width - t.width) < 1 })()`
  for (const [key, code, id] of [['ArrowRight', 39, 'game'], ['ArrowLeft', 37, 'pick'], ['ArrowLeft', 37, 'app'], ['ArrowRight', 39, 'pick'], ['End', 35, 'app'], ['Home', 36, 'pick']]) {
    await press(key, code)
    assert.equal(await js('document.activeElement.id'), `tab-${id}`, key)
    await until(under, `${key}：白線到位`)
  }
  for (const width of [380, 900, 1262]) { await size(width); await until(under, `${width} 寬：白線到位`) }
  await size(1240)
})

test('換分類會動，關掉動畫就直接到位', async () => {
  const moves = async motion => {
    await open('#/settings', '.set-row', { motion })
    await wait(600)
    return js(`(() => { document.querySelector('#tab-look').click(); return document.getAnimations().filter(a => a.constructor === Animation).length })()`)
  }
  assert.ok(await moves('on') >= 5, '白線和每一列')
  assert.equal(await moves('off'), 0)
})

test('每一類從最窄到大螢幕都不會擠破', async () => {
  view.give.broadcast = cast
  await fits(['#pick', '#game', '#look', '#app'].map(ready => ['live', '#/settings', ready]), [380, 420, 460, 899, 900, 1262, 1700])
})

test('整輪下來頁面沒有出錯', () => assert.deepEqual(errors, []))
