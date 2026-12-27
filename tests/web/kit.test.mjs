// 對局頁的出裝和海克斯清單，要跟著手上的海克斯、身上的裝備換
import { test, beforeEach } from 'node:test'
import assert from 'node:assert/strict'
import { read, js, open, push, size, squeezed, until, percent, WIDTHS, wait, errors } from './edge.mjs'
import { STATES, ready } from './states.mjs'

const names = await read('aramkit/res-augments.json')
// 犽宿平常就有的兩派，和一派平常沒有的
const OUTFITS = { crit: [123430, 3032, 6333, 3008, 3065, 3072], bruiser: [123430, 6333, 3065, 3006, 6665, 3046], ap: [3118, 4005, 4628, 3115, 3003, 3089] }
const NAMES = { crit: '暴擊', bruiser: '戰士', ap: 'AP', tank: '坦克' }, RATES = { crit: .6012, bruiser: .5874, ap: .5 }
const way = (key, { bought = [], next = null, rate = RATES[key], items = OUTFITS[key] } = {}) => ({ key, name: NAMES[key], rate, core: items.slice(0, 3), items, bought: bought.filter(id => items.includes(id)), next })
/** 主程式說現在該出哪一派、每一派各多少勝率、買了哪些、海克斯怎麼排 */
const now = (key, { bought = [], next = null, suited = null, offers = null, ways = null } = {}) => {
  const s = structuredClone(STATES['對局'].state)
  s.teams[0].players.find(p => p.me).championId = 157
  const all = key && (ways ?? [...new Set(['crit', 'bruiser', key])].map(k => way(k, { bought, next: k === key ? next : null })))
  const mine = all?.find(w => w.key === key)
  s.build = mine ? { ...s.build, key, core: mine.core, items: mine.items, bought, next } : null
  return { ...s, ways: all, suited, augments: offers && { ...STATES['選海克斯'].state.augments, offers } }
}
const drawn = () => until(`!document.querySelector('#kit').hidden && document.querySelector('.kit-way')?.children.length > 0`, '出裝畫出來')
const id = `a => Number(a.getAttribute('href').split('/').pop())`
/** 每一排：流派、勝率、是不是該出的、有沒有攤開、哪些裝備 */
const lanes = () => js(`[...document.querySelectorAll('.lane')].map(e => ({ name: e.querySelector('b').innerText, rate: e.querySelector('.lane-rate').innerText, now: e.classList.contains('now'), wide: e.classList.contains('wide'), items: [...e.querySelectorAll('.kit-way > a')].map(${id}) }))`)
const look = async () => { const l = (await lanes()).filter(l => l.wide); assert.equal(l.length, 1, '一次攤開一派'); return [l[0].name, l[0].items] }
const pick = name => js(`[...document.querySelectorAll('.lane')].find(e => e.querySelector('b').innerText === ${JSON.stringify(name)}).querySelector('label').click()`)
const list = () => js(`[...document.querySelectorAll('#hexes .hex')].map(e => [Number(e.getAttribute('href').split('/').pop()), e.querySelector('b.num').textContent])`)

beforeEach(ready)

test('一派一排：該出的在最上面、攤開整套；別派照勝率往下排、只放核心', async () => {
  await size(400)
  await open('#/live', '.live')
  await push(now('bruiser', { ways: [way('crit'), way('bruiser'), way('ap'), way('tank', { rate: .49, items: OUTFITS.ap })] }))
  await drawn()
  assert.deepEqual(await lanes(), [
    { name: '戰士', rate: '58.7%', now: true, wide: true, items: OUTFITS.bruiser },
    { name: '暴擊', rate: '60.1%', now: false, wide: false, items: OUTFITS.crit.slice(0, 3) },
    { name: 'AP', rate: '50.0%', now: false, wide: false, items: OUTFITS.ap.slice(0, 3) },
  ], '最多三派')
  await push(now('tank', { ways: [way('crit'), way('bruiser'), way('ap'), way('tank', { rate: .49, items: OUTFITS.ap })] }))
  assert.deepEqual((await lanes()).map(l => l.name), ['坦克', '暴擊', '戰士'], '該出的那一派勝率最低也一定在')
})

test('還沒進遊戲：照平常的來，最多人出的那一派在最上面', async () => {
  await size(400)
  await open('#/live', '.live')
  await push(now(null))
  await drawn()
  const rows = await lanes()
  assert.ok(rows.length >= 2 && rows[0].name === '暴擊' && rows[0].wide && rows[0].items.length === 6, JSON.stringify(rows))
  assert.ok(rows.slice(1).every(l => l.items.length === 3 && !l.wide && /^\d\d\.\d%$/.test(l.rate)), JSON.stringify(rows))
})

test('平常列哪幾派、每一派用哪一套：和寫進商店的讀同一份範例，結果要一樣', async () => {
  await open('#/live', '.live')
  for (const { why, builds, want } of await read('ui/styles.json'))
    assert.deepEqual(await js(`(async () => { const { profiles, styles } = await import('/js/ui/build.js'); return styles(${JSON.stringify(builds)}).map(s => s.key + ' ' + profiles(s)[0].winRate) })()`), want, why)
})

test('該先買的變了才切過去；自己點去看別派時不拉回來；沒有出裝時回平常的', async () => {
  await size(400)
  await open('#/live', '.live')
  await push(now('crit'))
  await drawn()
  assert.deepEqual(await look(), ['暴擊', OUTFITS.crit])
  await push(now('bruiser'))
  assert.deepEqual(await look(), ['戰士', OUTFITS.bruiser])
  await pick('暴擊')
  assert.deepEqual(await look(), ['暴擊', OUTFITS.crit])
  assert.deepEqual((await lanes()).map(l => [l.name, l.now]), [['戰士', true], ['暴擊', false]], '只是攤開來看，該出的還是在最上面')
  await push(now('bruiser', { bought: [3006], next: 123430 }))
  assert.deepEqual(await look(), ['暴擊', OUTFITS.crit], '該出的沒變，只是買了東西')
  const turned = now('bruiser')
  turned.build.core = [...turned.build.core].reverse()
  await push(turned)
  assert.deepEqual(await look(), ['暴擊', OUTFITS.crit], '同樣三件，只換了先後')
  await push(now('ap'))
  assert.deepEqual(await look(), ['AP', OUTFITS.ap], '該先買的變了')
  await push(now('bruiser'))
  await pick('暴擊')
  await pick('戰士')
  assert.deepEqual(await look(), ['戰士', OUTFITS.bruiser], '自己點回來')
  await push(now('crit'))
  assert.deepEqual(await look(), ['暴擊', OUTFITS.crit], '點回來之後就照樣跟著換')
  await push(now('ap'))
  await pick('戰士')
  await push(now(null))
  assert.equal((await look())[0], '暴擊')
})

test('買了的變暗、下一件框起來，圖不重畫；別派不框下一件', async () => {
  const marks = nth => js(`[...document.querySelectorAll('.lane')][${nth}] ? [...[...document.querySelectorAll('.lane')][${nth}].querySelectorAll('.kit-way > a')].map(a => (getComputedStyle(a.querySelector('img')).opacity === '1' ? '亮' : '暗') + (getComputedStyle(a).boxShadow === 'none' ? '' : '框')).join(' ') : '沒有這一排'`)
  const sizes = () => js(`[...document.querySelectorAll('.lane')].map(e => [...e.querySelectorAll('.kit-way img')].map(i => Math.round(i.getBoundingClientRect().width)))`)
  await size(400)
  await open('#/live', '.live')
  await push(now('crit'))
  await drawn()
  assert.equal(await marks(0), '亮 亮 亮 亮 亮 亮', '手上和身上都是空的')
  assert.deepEqual(await sizes(), [[32, 32, 32, 32, 22, 22], [26, 26, 26]], '核心和鞋子大，後面的小，別派更小')
  await js(`(window.kept = [...document.querySelectorAll('.kit-way > a')], true)`)
  await push(now('crit', { bought: [123430, 3008], next: 3032 }))
  await wait(400)   // 變暗有一小段動畫
  assert.deepEqual([await marks(0), await marks(1)], ['暗 亮框 亮 暗 亮 亮', '暗 亮 亮'])
  assert.ok(await js(`[...document.querySelectorAll('.kit-way > a')].every((a, i) => a === window.kept[i])`), '同一張圖')
  await push(now('bruiser', { bought: [123430, 3008], next: 6333 }))
  await wait(400)
  assert.deepEqual([await marks(0), await marks(1)], ['暗 亮框 亮 亮 亮 亮', '暗 亮 亮'])
  assert.ok(await js(`window.kept.slice(6).every(a => a.isConnected)`), '攤開只是變大，不重畫')
})

test('海克斯清單照現在的搭配排；三選一開著時先講那三張；手上和身上都空了就回到平常的', async () => {
  const some = Object.keys(names).filter(id => names[id].rarity === 'prismatic').slice(0, 10).map((id, i) => ({ id: Number(id), tier: 'S', gain: .2 - i / 50 }))
  const shown = rows => rows.map(a => [a.id, `${a.gain < 0 ? '−' : '+'}${percent(Math.abs(a.gain)).slice(0, -1)}`])
  await size(400)
  await open('#/live', '.live')
  await push(now('crit'))
  await drawn()
  await until(`document.querySelectorAll('#hexes .hex').length === 8`, '平常的清單')
  const usual = await list()
  await push(now('crit', { suited: some }))
  assert.deepEqual(await list(), shown(some.slice(0, 8)))
  const other = [{ ...some[4], gain: .3 }, ...some.slice(0, 4), { ...some[5], gain: -.012 }]
  await js(`(window.kept = document.querySelectorAll('#hexes .hex')[4], true)`)
  await push(now('crit', { suited: other }))
  assert.deepEqual(await list(), shown(other.slice(0, 8)))
  assert.ok(await js(`window.kept === document.querySelector('#hexes .hex')`), '同一張海克斯往上移，不是重畫')
  const offers = STATES['選海克斯'].state.augments.offers
  await push(now('crit', { suited: other, offers }))
  assert.deepEqual(await list(), shown(offers))
  await push(now('crit', { suited: other }))
  assert.deepEqual(await list(), shown(other.slice(0, 8)))
  await push(now('crit'))
  assert.deepEqual(await list(), usual)
})

test('海克斯寫出走每一派的勝率：欄名寫一次，亮的是這張適合的那一派，沒人玩的留白，沒資料就沒有這幾欄', async () => {
  const [a, b, c, d] = Object.keys(names).filter(id => names[id].rarity === 'prismatic').map(Number)
  const styles = (fits, ...rates) => ['crit', 'bruiser'].map((key, i) => ({ key, name: NAMES[key], rate: rates[i], fits: fits.includes(key) })).filter(s => s.rate)
  const some = [{ id: a, tier: 'S', gain: .05, styles: styles('bruiser', .65, .5512) }, { id: b, tier: 'A', gain: .02, styles: styles('bruiser', null, .61) }, { id: d, tier: 'A', gain: .015, styles: styles('crit bruiser', .62, .6) }, { id: c, tier: 'B', gain: .01, styles: [] }]
  const heads = () => js(`[...document.querySelectorAll('.hex-cols > span')].filter(e => e.checkVisibility()).map(e => e.innerText + (e.classList.contains('on') ? '亮' : ''))`)
  const cells = () => js(`[...document.querySelectorAll('#hexes .hex')].map(e => [...e.querySelectorAll('.by')].map(b => b.innerText + (b.classList.contains('on') ? '亮' : '')))`)
  const STRAIGHT = `[...document.querySelectorAll('#hexes .hex')].every(row => { const r = row.getBoundingClientRect(); return r.height < 50 && [...row.children].filter(e => e.checkVisibility()).every(e => { const x = e.getBoundingClientRect(); return x.top >= r.top - 1 && x.bottom <= r.bottom + 1 }) })`
  await open('#/live', '.live')
  for (const width of [400, 1280]) {
    await size(width)
    await push(now('crit', { suited: some }))
    await drawn()
    assert.deepEqual([await heads(), await cells()], [['暴擊', '戰士'], [['65.0', '55.1亮'], ['', '61.0亮'], ['62.0亮', '60.0亮'], ['', '']]], `寬 ${width}`)
    assert.ok(await js(STRAIGHT), `寬 ${width} 每一列都在同一條線上`)
    await push(now('bruiser', { suited: some }))
    assert.deepEqual([await heads(), (await cells())[0]], [['暴擊', '戰士'], ['65.0', '55.1亮']], '該出的換了，欄位不對調，這張是哪一派的牌也不變')
    await push(now('crit', { suited: some.map(s => ({ ...s, styles: [] })) }))
    assert.deepEqual([await heads(), await cells()], [[], [[], [], [], []]])
    assert.ok(await js(STRAIGHT), `寬 ${width} 沒有流派資料時版面一樣是好的`)
  }
})

test('對局中才打開程式，一開始就攤開該出的那一派', async () => {
  await size(400)
  await open('#/live', '.live')
  await push(now('bruiser'))
  await drawn()
  assert.deepEqual(await look(), ['戰士', OUTFITS.bruiser])
})

test('換到別派之後，每一種寬度都不會擠破，三派的勝率在同一條線上', async () => {
  await open('#/live', '.live')
  const bad = [], three = [way('crit'), way('bruiser'), way('ap')], some = Object.keys(names).filter(id => names[id].rarity === 'prismatic').slice(0, 5).map((id, i) => ({ id: Number(id), tier: 'S', gain: .2 - i / 50, styles: three.map(({ key, name, rate }) => ({ key, name, rate: rate + .1 })) }))
  for (const key of ['bruiser', 'ap']) {
    await push(now(key, { ways: three.map(w => (w.key === key ? way(key, { bought: w.items.slice(0, 2), next: w.items[2] }) : w)), suited: some }))
    for (const width of WIDTHS) {
      await size(width)
      await wait(80)
      for (const b of await squeezed()) bad.push(`${key} 寬 ${width} ${b}`)
      const wrapped = await js(`[...document.querySelectorAll('.lane')].filter(e => new Set([...e.querySelectorAll('.kit-way > a')].map(a => { const r = a.getBoundingClientRect(); return Math.round(r.top + r.height / 2) })).size > 1).map(e => e.querySelector('b').innerText)`)
      if (wrapped.length) bad.push(`${key} 寬 ${width} 折成兩行：${wrapped}`)
      const uneven = await js(`[...document.querySelectorAll('.hex-cols, #hexes .hex')].filter(row => new Set([...row.querySelectorAll('.by, :scope.hex-cols > span')].filter(e => e.checkVisibility()).map(e => Math.round(e.getBoundingClientRect().top))).size > 1).length`)
      if (uneven) bad.push(`${key} 寬 ${width} 有 ${uneven} 列各派的勝率高低不齊`)
    }
  }
  assert.deepEqual(bad, [])
})

test('頁面沒有出錯', () => assert.deepEqual(errors, []))
