// 霜線自己的更新：標題列、點開的卡片、換檔的畫面、設定那兩列。什麼時候下載、什麼時候換是主程式的事，這裡只看畫面和送出去的要求。
import { test } from 'node:test'
import assert from 'node:assert/strict'
import { view, saved, errors, js, until, open, click, type, press, wait, size, tell, sent, hint, fits, tab, spread } from './edge.mjs'

const CHANGES = [{ name: '自動剪片', about: '打完自動剪好。' }, { name: '小本子', about: null }]
const say = more => ({ state: 'ready', version: '0.1.1', from: '0.1.1', to: '0.2.0', progress: 0, changes: CHANGES, problem: null, seen: false, busy: null, show: false, arriving: null, ...more })
const NONE = { state: 'none', from: null, to: null, changes: null }
const now = more => { view.give.update = say(more) }
const MARK = `(() => { const e = document.querySelector('.fresh'); return e.checkVisibility() ? e.textContent : null })()`
const CARD = `document.querySelector('.fresh-card')?.matches(':popover-open') ?? false`
const watch = () => js(`window.asked = []; { const old = fetch; window.fetch = (u, o) => { if (o?.method === 'POST') asked.push([u.slice(5), JSON.parse(o.body)]); return old(u, o) } } void 0`)
/** 打開頁面，等它問過更新 */
async function visit(path, settings = {}) {
  view.asked.length = 0
  await open(path, '#titlebar .fresh', settings)
  for (let i = 0; i < 40 && !view.asked.includes('update'); i++) await wait(25)
  await wait(120)
  await watch()
}

test('標題列：有新版就說，全自動也一樣；關掉更新、選角和對局中都不提', async () => {
  for (const [updates, more, want] of [
    ['auto', {}, '更新'], ['ask', {}, '更新'], ['off', {}, null], ['auto', { busy: 'game' }, null], ['ask', { busy: 'game' }, null], ['ask', { busy: 'live' }, null],
    ['auto', { state: 'done' }, '已更新'], ['auto', { state: 'done', busy: 'game' }, null],
    ['auto', { state: 'failed', problem: '有檔案正被別的程式用著' }, '沒有更新成功'], ['auto', { state: 'failed', seen: true }, null],
    ['ask', { state: 'downloading', progress: .4 }, '下載中 40%'], ['auto', { state: 'downloading', progress: .999 }, '下載中 99%'], ['off', { state: 'downloading', progress: .4 }, null], ['auto', { state: 'downloading', progress: .4, busy: 'game' }, null], ['ask', NONE, null], ['ask', { state: 'dev', ...NONE, state: 'dev' }, null],
  ]) {
    now(more)
    await visit('#/live', { updates })
    assert.equal(await js(MARK), want, JSON.stringify([updates, more]))
  }
  now({ busy: 'game' })
  await visit('#/live', { updates: 'ask' })
  now({})
  await tell('update', {})
  await until(`${MARK} === '更新'`, '打完就出現')
  await tell('settings', { updates: 'off' })
  await until(`${MARK} === null`, '關掉就不提')
})

test('下載中就能點開看改了什麼，進度會走；下載完按鈕變成可以按，不必關掉重開', async () => {
  const BUTTON = `(() => { const b = document.querySelector('.fresh-card button'); return [b.textContent, b.disabled] })()`
  now({ state: 'downloading', progress: .3 })
  await visit('#/live', { updates: 'auto' })
  await click('.fresh')
  await until(CARD, '卡片打開')
  assert.deepEqual(await js(BUTTON), ['下載中', true])
  now({ state: 'downloading', progress: .8 })
  await tell('update', {})
  await until(`document.querySelector('.fresh-card .track').style.getPropertyValue('--v') === '0.8' && ${MARK} === '下載中 80%'`, '進度往前走')
  now({})
  await tell('update', {})
  await until(`${MARK} === '更新'`, '下載完')
  assert.deepEqual(await js(BUTTON), ['更新並重開', false])
  assert.equal(await js(CARD), true, '卡片還開著')
})

test('卡片：看得到從哪一版到哪一版、改了什麼；看過「已更新」就收起來', async () => {
  now({})
  await visit('#/live', { updates: 'ask' })
  await click('.fresh')
  await until(CARD, '卡片打開')
  assert.deepEqual(await js(`[...document.querySelectorAll('.fresh-card .was, .fresh-card .will, .fresh-card li, .fresh-card button')].map(e => e.textContent)`), ['0.1.1', '0.2.0', '自動剪片', '小本子', '更新並重開'])
  assert.equal(await hint('.fresh-card li'), '打完自動剪好。')
  await press('Escape', 27)
  await press('Escape', 27)
  await until(`!(${CARD})`, '按 Esc 收起來')
  await wait(100)
  assert.deepEqual(await js('asked'), [], '還沒更新，只是看看不算看過')

  now({ state: 'done' })
  view.give['update/seen'] = say({ ...NONE, version: '0.2.0' })
  await visit('#/live')
  await click('.fresh')
  await until(CARD, '卡片打開')
  assert.equal(await js(`document.querySelectorAll('.fresh-card button').length`), 0, '已經換好了，沒有東西要按')
  await click('.fresh')
  await until(`${MARK} === null`, '看過就不再掛著')
  assert.deepEqual(await js('asked'), [['update/seen', {}]])

  now({ state: 'failed', problem: '有檔案正被別的程式用著。現在還是 0.1.1，設定和紀錄都在。' })
  await visit('#/live')
  await click('.fresh')
  assert.deepEqual(await js(`[...document.querySelectorAll('.fresh-card .why, .fresh-card button')].map(e => e.textContent)`), ['有檔案正被別的程式用著。現在還是 0.1.1，設定和紀錄都在。', '再試一次'])
})

test('右下角的通知按了，視窗打開就直接翻到卡片；網頁還沒開好也不會漏掉', async () => {
  now({ show: true })
  await open('#/live', '.fresh-card', { updates: 'ask' })
  await until(CARD, '一打開就翻到')
  now({})
  await tell('update', {})
  await press('Escape', 27)
  await until(`!(${CARD})`, '收起來')
  await tell('update', {})
  await wait(150)
  assert.equal(await js(CARD), false, '不會自己又打開')
  now({ show: true })
  await tell('update', {})
  await until(CARD, '開著的時候按通知')
})

test('按下更新：線畫到視窗中間才交給主程式，位置要一樣；沒換成就回到原本的畫面', async () => {
  now({})
  view.give['update/apply'] = say({})
  for (const width of [420, 1240]) {
    await size(width)
    await visit('#/live', { updates: 'ask' })
    await click('.fresh')
    await click('.fresh-card button')
    await until('asked.length', '交給主程式')
    const [[what, { x, y, width: w, asked }]] = await js('asked'), box = await js(`(({ x, y, width }) => ({ x, y, width }))(document.querySelector('.turning .track').getBoundingClientRect())`)
    assert.deepEqual([what, asked, { x, y, width: w }], ['update/apply', true, box])
    assert.ok(Math.abs(box.x + box.width / 2 - width / 2) < 1 && box.width === Math.min(640, width - 96), JSON.stringify(box))
    assert.equal(await js(`document.elementFromPoint(20, 300).closest('.turning') !== null`), true, '整個視窗都蓋住')
    assert.equal(await js(`document.querySelectorAll('.turning').length`), 1)
  }
  view.give['update/apply'] = null
  await visit('#/live', { updates: 'ask' })
  await click('.fresh')
  await click('.fresh-card button')
  await until(`asked.length && !document.querySelector('.turning')`, '沒換成，蓋著的畫面收掉')
  assert.equal(await js(CARD), false)
  assert.equal(await js(MARK), '更新', '還可以再按')
})

test('主程式要自己換的時候，先畫好再交出去，而且不說是使用者按的', async () => {
  now({})
  view.give['update/apply'] = say({})
  await visit('#/champions')
  await tell('update', { turn: true })
  await tell('update', { turn: true })
  await until('asked.length', '交給主程式')
  await wait(150)
  assert.deepEqual((await js('asked')).map(([what, body]) => [what, body.asked]), [['update/apply', false]], '重複叫也只換一次')
  await visit('#/live')
  await tell('update', { turn: true, asked: true })
  await until('asked.length', '從右鍵選單按的')
  assert.equal(await js('asked[0][1].asked'), true)
})

test('換好重開：第一眼接著換檔的畫面，有內容了才說開好了，換檔程式讓開才淡掉', async () => {
  const arrived = async () => (await sent()).filter(m => m.type === 'arrived').length
  for (const ok of [true, false]) {
    now({ ...NONE, arriving: { from: '0.1.1', to: '0.2.0', ok } })
    await open('#/live', '.turning', { motion: 'on' })
    assert.deepEqual(await js(`(e => [e.querySelector('.was').textContent, e.querySelector('.will').textContent, e.style.getPropertyValue('--v'), e.classList.contains('undone')])(document.querySelector('.turning .track'))`), ['0.1.1', '0.2.0', ok ? '1' : '0', !ok])
    assert.equal(await js(`document.querySelector('.turning').getAnimations({ subtree: true }).length`), 0, '點一出現就在那裡，不再走一次')
    await until(`chrome.webview.sent.some(m => m.type === 'arrived')`, '跟主程式說開好了')
    assert.ok(await js(`document.querySelector('#outlet h1')?.textContent`), '這時下面已經有內容')
    await wait(200)
    assert.equal(await js(`!!document.querySelector('.turning')`), true, '換檔程式還蓋著，先不要動')
    now(NONE)
    await tell('update', { arrived: true })
    await until(`!document.querySelector('.turning')`, '露出平常的畫面')
    assert.equal(await arrived(), 1)
  }
  now(NONE)
  await open('#/live', '#outlet h1')
  await until(`chrome.webview.sent.some(m => m.type === 'arrived')`, '沒有畫面要接，也要說開好了')
  assert.equal(await js(`!!document.querySelector('.turning')`), false)
})

test('設定：預設全自動、改了會存；那一列照狀況變，選角和對局中不能按', async () => {
  const SPOT = `document.querySelector('#update .fresh-now').innerText.trim()`
  now(NONE)
  await visit('#/settings')
  await until(`document.querySelector('#update')`, '更新那一區')
  await tab('app')
  assert.deepEqual(await js(`[...document.querySelectorAll('#update .set-row strong')].map(e => e.textContent)`), ['自動更新', '霜線 0.1.1'])
  assert.equal(await js(`document.querySelectorAll('#update p').length`), 0, '不放說明小字')
  assert.deepEqual(await js(`[...document.querySelectorAll('#set-updates label')].map(e => (e.control.checked ? '✓' : '') + e.textContent)`), ['✓全自動', '提醒我', '關'])
  await click('#set-updates label:nth-of-type(2)')
  await wait(100)
  assert.deepEqual(saved, [{ updates: 'ask' }])

  view.give['update/check'] = say(NONE)
  await click('#update .fresh-now button')
  await until(`${SPOT} === '已經是最新版'`, '問過了')
  assert.deepEqual(await js('asked'), [['update/check', {}]])
  for (const [more, want, stuck] of [
    [{ state: 'checking' }, '檢查中'], [{ state: 'downloading', progress: .5 }, '0.2.0'], [{ state: 'downloading', busy: 'game' }, '打完再下載'], [{ state: 'downloading', progress: .5, busy: 'live' }, '0.2.0'],
    [{}, '更新到 0.2.0', false], [{ busy: 'game' }, '打完再更新', true], [{ busy: 'live' }, '直播完再更新', true], [{ busy: 'clips' }, '剪完再更新', true], [{ busy: 'join' }, '匯出完再更新', true], [{ state: 'failed', problem: '新版打不開' }, '再試一次', false],
    [{ ...NONE, problem: '現在連不上 GitHub，晚點再試' }, '現在連不上 GitHub，晚點再試'], [{ ...NONE, busy: 'game' }, '打完再檢查'], [NONE, '已經是最新版'],
  ]) {
    now(more)
    await tell('update', {})
    await until(`${SPOT} === ${JSON.stringify(want)}`, `${JSON.stringify(more)} 要寫「${want}」`)
    assert.equal(await js(`document.querySelector('#update .fresh-now button')?.disabled ?? null`), stuck ?? null, want)
  }
  now({ state: 'downloading', progress: .25 })
  await tell('update', {})
  await until(`document.querySelector('#update .fresh-now .track')?.style.getPropertyValue('--v') === '0.25'`, '下載進度')
  now({ state: 'downloading', progress: .75 })
  await tell('update', {})
  await until(`document.querySelector('#update .fresh-now .track').style.getPropertyValue('--v') === '0.75'`, '進度往前走')

  now({ ...NONE, state: 'dev' })
  await visit('#/settings')
  await until(`document.querySelector('#update')`, '更新那一區')
  await tab('app')
  assert.equal(await js(`document.querySelectorAll('#update .set-row').length`), 1, '開發版沒有東西可以選')
  view.give.update = null
  await open('#/settings', '#data')
  assert.equal(await js(`!!document.querySelector('#update')`), false, '問不到就不出現')
})

test('搜尋「自動更新」「檢查更新」：直接到那一列，返回到設定平常的上一層', async () => {
  now(NONE)
  for (const [word, id] of [['自動更新', 'set-updates'], ['檢查更新', 'set-version-now'], ['新版', 'set-updates']]) {
    await visit('#/champions')
    await click('.find')
    await until(`!!document.querySelector('.finder[open]')`, '搜尋')
    await type('#q', word)
    await click('.find-row')
    await until(`location.hash.startsWith('#/settings') && !!document.querySelector('#${id}')`, `${word} 跳到那一列`)
    assert.equal(await js(`document.querySelector('.finder').open`), false)
    assert.equal(await js(`history.state.from`), null)
    await js(`history.back()`)
    await until(`!!document.querySelector('.rt-row')`, '回到原本那一頁')
  }
})

test('標題列多了更新也不會擠：字不折行，關閉鈕都在畫面裡', async () => {
  for (const more of [{}, { state: 'downloading', progress: .999 }, { state: 'done' }, { state: 'failed', problem: '新版打不開' }]) {
    now(more)
    await spread([380, 400, 420, 460, 480, 899, 900, 1280], async width => {
      await size(width)
      await visit('#/live')
      const bad = await js(`[...document.querySelectorAll('#titlebar > *, #titlebar .win button')].filter(e => e.checkVisibility()).map(e => [e.className || e.ariaLabel, e.getBoundingClientRect(), [...e.childNodes].some(c => c.nodeType === 3 || c.matches?.('span')) && (() => { const r = document.createRange(); r.selectNodeContents(e); return r.getBoundingClientRect().height })()]).filter(([, r, tall]) => r.right > innerWidth + .5 || r.left < 0 || tall > 30).map(([n, r, tall]) => n + ' ' + Math.round(r.right) + ' ' + tall)`)
      assert.deepEqual(bad, [], `${width} ${JSON.stringify(more)}`)
    })
  }
  await size(1240)
})

test('字最長的時候，小視窗到大螢幕都不會擠破；卡片不會跑出畫面', async () => {
  now({ state: 'failed', problem: '有檔案正被別的程式用著。現在還是 0.1.1，設定和紀錄都在。' })
  await fits([['live', '#/live', 'body:has(.fresh:not([hidden])) .page h1'], ['live', '#/settings', 'body:has(.fresh:not([hidden])) #update']], [380, 420, 899, 900, 1280])
  for (const width of [380, 899, 900, 1280]) {
    await size(width)
    await visit('#/live')
    await click('.fresh')
    const { left, right, top } = await js(`(({ left, right, top }) => ({ left, right, top }))(document.querySelector('.fresh-card').getBoundingClientRect())`)
    assert.ok(left >= 0 && right <= width && top > 0, `${width}：${left}～${right}`)
  }
  await size(1240)
  assert.deepEqual(errors, [])
})
