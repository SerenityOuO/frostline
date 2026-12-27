// 小視窗的隊友頭像：選角時標英雄的 T 級，和候補席同一種寫法，指著看得到勝率
import { hint, spread } from './edge.mjs'
import { test } from 'node:test'
import assert from 'node:assert/strict'
import { view, js, open, percent, point, push, size } from './edge.mjs'
import { STATES, RARE, ready, show } from './states.mjs'

test.beforeEach(() => { view.ratings = true })   // 這幾項是隱藏分打開時的頭像；關著的在最後一項

const tiers = () => js(`[...document.querySelectorAll('#crowd .who-is')].map(e => e.querySelector('.seat-tier').textContent)`)

test('選角時隊友頭像上標 T 級，指著看得到勝率；還沒選好、沒有資料和已經開打都不標', async () => {
  ready()
  await size(460, 860)
  await open('#/live', '.live')
  for (const name of ['候補席', '三張卡']) {
    const { players } = STATES[name].state.teams[0], i = players.findIndex(p => p.champion?.tier && !p.me)
    await show(name)
    assert.deepEqual(await tiers(), players.map(p => p.champion?.tier ?? ''), name)
    assert.match(await hint(`#crowd .who-is:nth-of-type(${i + 1})`), new RegExp(`${players[i].champion.tier}\\s*${percent(players[i].champion.winRate)}`))
  }
  const picking = structuredClone(STATES.候補席.state)
  picking.teams[0].players[1].champion = null
  await push(picking)
  assert.equal((await tiers())[1], '', '換回還在挑，標籤要拿掉')
  await show('對局')
  assert.ok((await tiers()).every(t => t === ''), '開打之後不標')
})

// 看得到的小頭像：第幾位、報讀的字、蓋到自己頭像多少、有沒有碰到別人的東西
const SWAPS = one => js(`(() => { const box = e => e.getBoundingClientRect(), over = (a, b) => Math.max(0, Math.min(a.right, b.right) - Math.max(a.left, b.left)) * Math.max(0, Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top))
  return [...document.querySelectorAll('${one}')].map((e, i) => [e, i]).filter(([e]) => e.querySelector('.swap')?.checkVisibility({ opacityProperty: true })).map(([e, i]) => { const s = box(e.querySelector('.swap')), face = box(e.querySelector('.who-face, .duel-face'))
    const near = [...document.querySelectorAll('.who-face, .who-name, .who-float > .num, .who-float > .seat-tier, .duel-face, .duel-name *, .party')].filter(o => o.checkVisibility() && o !== e.querySelector('.who-face, .duel-face') && over(s, box(o)) > 4).map(o => o.className || o.textContent)
    return { i, alt: e.querySelector('.swap img').alt, on: over(s, face) / (face.width * face.height), near } }) })()`)

test('隊友換成誰會更搭：滑鼠移到他身上才出現，掛在他的頭像角落，不蓋住他是誰，也不碰到旁邊的人和字；移開、不必換、開打後都沒有', async () => {
  ready()
  const mate = RARE.候補席有最配的.state.teams[0].players.findIndex(p => p.swap)
  await spread([[380, '#crowd .who-is'], [460, '#crowd .who-is'], [880, '#crowd .who-is'], [1200, '.duel-row'], [1280, '.duel-row'], [1920, '.duel-row']], async ([width, one]) => {
    await size(width, 860)
    await open('#/live', '.live')
    const him = `${one}:nth-of-type(${mate + 1})`, other = `${one}:nth-of-type(${mate + 2})`
    await point()
    await show('候補席')
    await point(him)
    assert.deepEqual(await SWAPS(one), [], `${width} 寬：不必換`)
    await point()
    await show('候補席有最配的')
    assert.deepEqual(await SWAPS(one), [], `${width} 寬：沒有指著誰`)
    await point(other)
    assert.deepEqual(await SWAPS(one), [], `${width} 寬：指著別人`)
    await point(him)
    const [swap, ...more] = await SWAPS(one)
    assert.deepEqual([swap.i, swap.alt, swap.near, more], [mate, '換凱爾更搭', [], []], `${width} 寬`)
    assert.ok(swap.on > .01 && swap.on < .3, `${width} 寬：蓋到他自己的頭像 ${(swap.on * 100).toFixed(0)}%`)
    const { tier, winRate } = RARE.候補席有最配的.state.teams[0].players[mate].swap, words = i => hint(`${one}:nth-of-type(${i + 1})${one === '.duel-row' ? ' .duel-face' : ''}`)
    assert.match(await words(mate), new RegExp(`換凱爾更搭\\s*${tier}\\s*${percent(winRate)}`))
    assert.match(await words(mate + 1), /最配隊友，不用換/)
    await show('載入')
    assert.deepEqual(await SWAPS(one), [], `${width} 寬：開打之後`)
  })
})

test('隊友的 T 級不會蓋到標題或旁邊的人，最窄的視窗也一樣', async () => {
  ready()
  await open('#/live', '.live')
  for (const width of [380, 460, 880]) {
    await size(width, 860)
    await show('候補席')
    const [head, ...marks] = await js(`(() => { const box = e => { const r = e.getBoundingClientRect(); return [r.left, r.top, r.right, r.bottom] }; return [box(document.querySelector('#crowd header h2')), ...[...document.querySelectorAll('#crowd .seat-tier:not(:empty)')].map(box)] })()`)
    assert.ok(marks.length >= 3)
    marks.forEach((m, i) => {
      assert.ok(m[1] >= head[3] || m[0] >= head[2], `${width} 寬：第 ${i + 1} 個壓到標題`)
      if (i) assert.ok(m[0] >= marks[i - 1][2], `${width} 寬：第 ${i + 1} 個壓到旁邊的人`)
    })
  }
})

test('隱藏分關著：選角時放四位隊友的 T 級和勝率，沒有名字；指著才說換誰更搭，開打後收起來', async () => {
  view.ratings = false
  ready()
  const { players } = RARE.候補席有最配的.state.teams[0], others = players.filter(p => !p.me), at = others.findIndex(p => p.swap), one = i => `#mates .seat:nth-of-type(${i + 1})`
  const SHOWN = `[...document.querySelectorAll('#mates .swap')].map((e, i) => e.checkVisibility({ opacityProperty: true }) ? i : -1).filter(i => i >= 0)`
  for (const width of [380, 460, 1280]) {
    await size(width, 860)
    await open('#/live', '.live')
    await point()
    await show('候補席有最配的')
    assert.deepEqual(await js(`[...document.querySelectorAll('#mates .seat')].map(e => [e.querySelector('.seat-tier').textContent, e.querySelector('.seat-rate').textContent])`), others.map(p => [p.champion?.tier ?? '', p.champion?.winRate == null ? '—' : percent(p.champion.winRate).slice(0, -1)]))
    const words = await js(`document.querySelector('#mates').textContent`)
    for (const p of others) if (p.name) assert.ok(!words.includes(p.name), '不放名字')
    assert.deepEqual(await js(SHOWN), [], '沒有指著誰')
    await point(one(at))
    assert.deepEqual(await js(SHOWN), [at], `${width} 寬：指著他`)
    const { tier, winRate } = others[at].swap
    assert.match(await hint(one(at)), new RegExp(`換凱爾更搭\\s*${tier}\\s*${percent(winRate)}`))
    assert.match(await hint(one(at + 1)), /最配隊友，不用換/)
    await point()
    await show('載入')
  }
})
