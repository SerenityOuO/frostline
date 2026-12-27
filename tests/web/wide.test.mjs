// 全螢幕的版面（web/css/wide.css）：寬到 1700 才換，平常大小一點都不能變
import { test, beforeEach } from 'node:test'
import assert from 'node:assert/strict'
import { click, errors, hint, js, open, size, type, until, wait, calm } from './edge.mjs'
import { STATES, ready, show } from './states.mjs'

const q = JSON.stringify
/** 等程式照現在的樣子排過一次 */
const drawn = () => js('new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))')
const resize = async (width, height) => { await size(width, height); await until(`innerWidth === ${width}`, `${width} 寬`); await drawn() }
const spot = selector => js(`(() => { const r = document.querySelector(${q(selector)}).getBoundingClientRect(); return { left: Math.round(r.left), right: Math.round(r.right), top: Math.round(r.top), bottom: Math.round(r.bottom) } })()`)
/** 排行表：看得到幾個表頭、每一直欄有幾列、是不是照名次先往下再往右、基準線有沒有對準自己那個表頭的「五成」 */
const TABLE = `(() => {
  const seen = s => [...document.querySelectorAll(s)].filter(e => e.checkVisibility()), middle = e => { const r = e.getBoundingClientRect(); return r.left + r.width / 2 }
  const rows = seen('.rt-row').map(e => e.getBoundingClientRect()), lefts = [...new Set(rows.map(r => Math.round(r.left)))]
  const lines = seen('.rt-guide .frostline').map(middle), bases = seen('.rt-base').map(middle)
  return { heads: seen('.rt-head').length, sides: lefts.map(x => rows.filter(r => Math.round(r.left) === x).length), inOrder: rows.every((r, i) => !i || r.top > rows[i - 1].top || r.left > rows[i - 1].left),
    aligned: lines.length === bases.length && lines.every((x, i) => Math.abs(x - bases[i]) < 1.5) }
})()`

beforeEach(async () => { ready(); await size(1262, 890) })

test('長的排行表：平常一路往下排，全螢幕分成左右兩半，各有自己的表頭和基準線', async () => {
  for (const path of ['#/champions', '#/augments', '#/items']) {
    await size(1262, 890)
    await open(path, '.rt-row')
    const { sides: [all], ...rest } = await js(TABLE)
    assert.deepEqual(rest, { heads: 1, inOrder: true, aligned: true }, `${path} 平常`)
    await resize(1699, 890)
    assert.deepEqual((await js(TABLE)).sides, [all], `${path} 差一點點還不換`)
    for (const width of [1700, 1920, 2194]) {
      await resize(width, 1000)
      assert.deepEqual(await js(TABLE), { heads: 2, sides: [Math.ceil(all / 2), Math.floor(all / 2)], inOrder: true, aligned: true }, `${path} ${width} 寬`)
    }
  }
})

test('找到只剩一個時，右半邊不會留一個空的表頭，左半邊留在原地；清掉又回來', async () => {
  await open('#/champions', '.rt-row')
  await resize(1920, 1040)
  const head = await spot('.rt-head')
  await type('.field input', '犽宿')
  await until(`document.querySelectorAll('.rt-row').length === 1`, '只剩一位')
  await drawn()
  assert.deepEqual(await js(TABLE), { heads: 1, sides: [1], inOrder: true, aligned: true })
  assert.deepEqual(await spot('.rt-head'), head)
  await js(`(() => { const i = document.querySelector('.field input'); i.value = ''; i.dispatchEvent(new Event('input', { bubbles: true })) })()`)
  await until(`document.querySelectorAll('.rt-row').length > 1`, '全部回來')
  assert.equal((await js(TABLE)).heads, 2)
})

test('設定頁：小視窗、大視窗、放到最大都一樣，一次一類', async () => {
  await open('#/settings', '#tools')
  const seen = () => js(`[...document.querySelectorAll('.settings .block')].filter(e => e.checkVisibility()).map(e => e.id)`)
  assert.deepEqual(await seen(), ['tools'])
  for (const [width, height] of [[1920, 1040], [2194, 1186], [460, 860], [1262, 890]]) {
    await resize(width, height)
    assert.deepEqual([await seen(), await js(`document.querySelector('.tabs').checkVisibility()`)], [['tools'], true], `${width} 寬還在原本那一類`)
    await click('#tab-look')
    assert.deepEqual(await seen(), ['look'], `${width} 寬換得過去`)
    await click('#tab-tools')
  }
})

test('對局頁：全螢幕時英雄在左邊、其他在右邊而且放大；平常大小不放大', async () => {
  await open('#/live', '.live')
  await show('候補席')
  for (const [width, height, much] of [[460, 860, 1], [880, 860, 1], [1262, 890, 1], [1707, 912, 1.25], [1920, 1040, 1.5], [2194, 1186, 1.5]]) {
    await resize(width, height)
    assert.equal(await js(`document.querySelector('#kit').currentCSSZoom`), much, `${width} 寬`)
    if (much === 1) continue
    const hero = await js(`(() => { const r = document.querySelector('#lead').getBoundingClientRect(); return Math.round(r.right) })()`)
    for (const id of ['#bench', '#mates', '#kit']) assert.ok((await spot(id)).left > hero, `${width} 寬：${id} 在英雄右邊`)
  }
})

test('動畫關掉時，換視窗大小一格就到位；不會一層一層慢慢傳下去，那時候點東西會點到旁邊', async () => {
  for (const [who, motion, reduce] of [['設定關掉', 'off', false], ['系統關掉', 'on', true]]) {
    await calm(reduce)
    await size(1920, 1040)
    await open('#/live', '.live', { motion })
    await show('對局')
    const [moving] = await Promise.all([js(`new Promise(done => addEventListener('resize', () => {
      const seen = []; (function look() { seen.push(document.getAnimations().filter(a => a instanceof CSSTransition).length); seen.length < 6 ? requestAnimationFrame(look) : done(seen) })()
    }, { once: true }))`), size(1190, 890)])
    assert.deepEqual(moving, [0, 0, 0, 0, 0, 0], who)
  }
})

test('放大之後換東西，還是從原本的位置滑過去', async () => {
  const { state } = STATES.對局, swapped = { ...state, suited: [...state.suited].reverse() }
  for (const [width, height] of [[1262, 890], [1920, 1040]]) {
    await size(width, height)
    await open('#/live', '.live', { motion: 'on' })
    await show('對局')
    await until(`!document.getAnimations().some(a => a.constructor === Animation && a.playState === 'running')`, '都停下來')
    // 換的那一刻停在動畫的第一格，每一張都要還在原本的地方
    const moved = await js(`(() => {
      const spots = () => new Map([...document.querySelectorAll('#hexes .hex')].map(e => [e.getAttribute('href'), e.getBoundingClientRect()])), was = spots()
      chrome.webview.emit('live', ${q(swapped)})
      const after = spots(), all = document.getAnimations().filter(a => a.constructor === Animation)
      for (const a of all) { a.pause(); a.currentTime = 0 }
      const start = spots()
      return [...was].filter(([k]) => start.has(k)).map(([k, r]) => ({ off: Math.round(Math.hypot(start.get(k).left - r.left, start.get(k).top - r.top)), far: Math.round(Math.abs(after.get(k).top - r.top)) }))
    })()`)
    assert.ok(moved.length > 1, `${width} 寬：換了先後，同一張還在的有 ${moved.length} 張`)
    assert.deepEqual(moved.filter(m => m.off > 1), [], `${width} 寬`)
  }
})

test('提示框跟著它指的那一塊一起放大，貼在旁邊、不超出畫面；到沒放大的頁面又變回來', async () => {
  // 離指著的那個東西多遠、左右有沒有對正、有沒有整個在畫面裡
  const near = selector => js(`(() => {
    const t = document.querySelector('.tip'), a = t.getBoundingClientRect(), b = document.querySelector(${q(selector)}).getBoundingClientRect()
    return { much: t.currentCSSZoom, gap: Math.round(Math.max(a.top - b.bottom, b.top - a.bottom)), beside: Math.abs(a.left + a.width / 2 - b.left - b.width / 2) < 2 || a.left < 13 || a.right > innerWidth - 13, inside: a.left >= 0 && a.top >= 0 && a.right <= innerWidth && a.bottom <= innerHeight }
  })()`)
  for (const [width, height, much] of [[1262, 890, 1], [1707, 912, 1.25], [1920, 1040, 1.5]]) {
    await resize(width, height)
    await open('#/live', '.live')
    for (const [name, it] of [['對局', '.kit-way > a'], ['候補席', '#bench .seat'], ['候補席', '.kit-way > a:last-child']]) {
      await show(name)
      await wait(300)   // 隊友晚一點才排進來，會把候補席往上推
      await hint(it)
      await drawn()
      assert.deepEqual(await near(it), { much, gap: 10, beside: true, inside: true }, `${width} 寬「${name}」的 ${it}`)
    }
  }
  await js(`location.hash = '#/champions/157'`)
  await until(`!!document.querySelector('.path a')`, '英雄頁')
  await wait(300)
  await hint('.path a')
  await drawn()
  assert.deepEqual(await near('.path a'), { much: 1, gap: 10, beside: true, inside: true })
})

test('視窗變大變小，選單旁的白線一直停在現在這一頁', async () => {
  const off = () => js(`(() => { const [a, m] = ['.nav a[aria-current]', '.nav-mark'].map(s => document.querySelector(s).getBoundingClientRect()); return Math.abs(a.top + a.height / 2 - m.top - m.height / 2) })()`)
  for (const [path, ready] of [['#/champions', '.rt-row'], ['#/settings', '#tools']]) {
    await resize(1262, 890)
    await open(path, ready)
    for (const [width, height] of [[1262, 890], [2194, 1186], [960, 640], [460, 860], [1262, 890]]) {
      await resize(width, height)
      if (width >= 900) assert.ok(await off() < 1, `${path} ${width}×${height}：差 ${await off()}`)
    }
  }
})

test('頁面沒有出錯', () => assert.deepEqual(errors, []))
