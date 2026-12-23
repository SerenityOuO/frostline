// 設定頁「複製 ID 與直播」和它在搜尋裡的項目
import { test } from 'node:test'
import assert from 'node:assert/strict'
import { view, saved, errors, js, until, open, click, type, wait, size, tell } from './edge.mjs'

const sound = (name, label, on, more = {}) => ({ name, process: 7, only: false, label, on, open: true, ...more })
const SOUNDS = [sound('chrome', '影片 - Google Chrome', true), sound('notepad', '筆記 (notepad)', false), sound('League of Legends', 'LOL 遊戲（未開啟）', true, { process: 0, open: false })]
const ROWS = `[...document.querySelectorAll('.sounds label')].map(e => (e.querySelector('input').checked ? '✓' : '') + e.textContent)`
const TITLES = `[...document.querySelectorAll('#tools .set-row:not([hidden]) strong')].map(e => e.textContent)`
// 記下頁面送了什麼出去，主程式的回答照 view.give
const watch = () => js(`window.asked = []; { const old = fetch; window.fetch = (u, o) => { if (o?.method === 'POST') asked.push([u.slice(5), JSON.parse(o.body)]); return old(u, o) } } void 0`)

test('四列照順序放在「遊戲中」後面，沒有說明小字；勾選的和遊戲在上面，其他開著的程式收起來', async () => {
  view.give.broadcast = { running: false, sounds: SOUNDS }
  await open('#/settings', '#tools', { convertId: true, idTwoLines: false })
  assert.deepEqual(await js(TITLES), ['自動轉換 ID', '名稱和 # 分成兩行', '直播模式（DC 選 720P 也清楚）', '直播帶哪些聲音'])
  assert.equal(await js(`document.querySelector('#tools').previousElementSibling.id`), 'game')
  assert.equal(await js(`document.querySelectorAll('#tools p').length`), 0)
  assert.deepEqual(await js(ROWS), ['✓影片 - Google Chrome', '✓LOL 遊戲（未開啟）', '筆記 (notepad)'])
  assert.deepEqual(await js(`[...document.querySelectorAll('#tools .fold')].map(e => [e.open, e.querySelectorAll('label').length])`), [[false, 1]])
  assert.deepEqual(await js(`['set-convertId', 'set-idTwoLines', 'set-live'].map(id => document.getElementById(id).querySelector('input').checked)`), [true, false, false])
  view.give.broadcast = { running: false, sounds: [SOUNDS[0], { ...SOUNDS[2], on: false }] }
  await open('#/settings', '#tools')
  assert.deepEqual(await js(ROWS), ['✓影片 - Google Chrome', 'LOL 遊戲（未開啟）'], '遊戲沒勾也在上面')
  assert.equal(await js(`document.querySelector('#tools .fold').offsetHeight`), 0, '沒有其他程式就不出現')
})

test('切換會存、會告訴主程式；選單那邊改了，這裡跟著變而且不丟焦點、不搬家', async () => {
  view.give.broadcast = { running: false, sounds: SOUNDS }
  await open('#/settings', '#tools', { convertId: true, idTwoLines: true })
  await watch()
  await click('#set-convertId input')
  await wait(100)
  assert.deepEqual(saved, [{ convertId: false }])
  view.give.broadcast = { running: true, sounds: SOUNDS.map(s => ({ ...s, on: true })) }
  await click('#tools .fold > summary')
  await click('.fold .sounds input')
  await until(`document.querySelector('#set-live input').checked`, '直播開關跟著變')
  assert.deepEqual(await js('asked'), [['broadcast/sound', { ...SOUNDS[1], on: true }]])
  assert.equal(await js(`document.activeElement === document.querySelector('.fold .sounds input')`), true, '勾了還是留在原本的位置')
  await click('#set-live input')
  await wait(100)
  assert.deepEqual(await js('asked[1]'), ['broadcast/live', { on: false }])

  view.give.broadcast = { running: false, sounds: [SOUNDS[1], SOUNDS[2]] }
  await tell('broadcast', {})
  await tell('settings', { convertId: true, idTwoLines: false })
  await until(`document.querySelectorAll('.sounds label').length === 2`, '清單更新')
  assert.deepEqual(await js(ROWS), ['✓LOL 遊戲（未開啟）', '筆記 (notepad)'])
  assert.deepEqual(await js(`['set-convertId', 'set-idTwoLines', 'set-live'].map(id => document.getElementById(id).querySelector('input').checked)`), [true, false, false])
})

test('沒有虛擬音效裝置：聲音那一列和清單都不出現', async () => {
  view.give.broadcast = { running: false, sounds: null }
  await open('#/settings', '#tools')
  assert.deepEqual(await js(TITLES), ['自動轉換 ID', '名稱和 # 分成兩行', '直播模式（DC 選 720P 也清楚）'])
  assert.equal(await js(`['.sounds', '#set-sounds', '#tools .fold'].reduce((sum, s) => sum + document.querySelector(s).offsetHeight, 0)`), 0)
})

test('搜尋點設定項目：直接到那一列，返回到平常的上一層', async () => {
  view.give.broadcast = { running: false, sounds: SOUNDS }
  for (const [words, name, id] of [['自動轉換', '自動轉換 ID', 'convertId'], ['分成兩行', '名稱和 # 分成兩行', 'idTwoLines'], ['直播模式', '直播模式', 'live'], ['哪些聲音', '直播帶哪些聲音', 'sounds']]) {
    await size(1240, 420) // 矮一點，那一列才會在畫面外
    await open('#/champions', '.rt-row')
    await click('.find')
    await until(`!!document.querySelector('.finder[open]')`, '搜尋')
    await type('#q', words)
    assert.equal(await js(`document.querySelector('.find-row span').textContent`), name)
    await click('.find-row')
    await until(`(() => { const r = document.querySelector('#set-${id}')?.getBoundingClientRect(); return r && r.top >= 0 && r.bottom <= innerHeight })()`, `跳到${name}`)
    assert.equal(await js(`document.querySelector('.finder').open`), false)
    assert.equal(await js(`history.state.from`), null)
    await js(`history.back()`)
    await until(`!!document.querySelector('.rt-row')`, '回到原本那一頁')
  }
  await size(1240)
})

test('窄視窗和很長的標題都不會擠破', async () => {
  view.give.broadcast = { running: false, sounds: [sound('app', '很長的標題'.repeat(12), true), ...SOUNDS] }
  for (const width of [360, 600, 960, 1200]) {
    await size(width)
    await open('#/settings', '.sounds label')
    await js(`document.querySelector('#tools .fold').open = true`)
    assert.equal(await js(`[...document.querySelectorAll('#tools .toggle')].every(e => e.getBoundingClientRect().right <= innerWidth && e.offsetWidth === 38)`), true, `${width} 寬`)
  }
  await size(1240)
})

test('整輪下來頁面沒有出錯', () => assert.deepEqual(errors, []))
