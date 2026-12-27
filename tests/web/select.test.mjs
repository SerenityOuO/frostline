// 選角畫面與英雄評級的網頁測試
import { hint, tab } from './edge.mjs'
import { test, beforeEach } from 'node:test'
import assert from 'node:assert/strict'
import { read, view, saved, errors, js, until, open, click, push, size, wait, percent } from './edge.mjs'
import { STATES, RARE, mine, ready, show } from './states.mjs'

const heroes = await read('aramkit/res-champions.json')
const id = `Number(e.getAttribute('href')?.split('/').pop() ?? 0)`
const CARDS = `[...document.querySelectorAll('.deal-card')].map(e => ({ id: ${id}, name: e.querySelector('strong').textContent, tier: e.querySelector('.metal')?.textContent ?? null, rate: e.querySelector('.rate')?.textContent ?? null, best: e.classList.contains('best') }))`
const SEATS = `[...document.querySelectorAll('#bench .seat')].map(e => ({ id: ${id}, tier: e.querySelector('.seat-tier').textContent, rate: e.querySelector('.seat-rate').textContent, held: e.classList.contains('held'), best: e.classList.contains('best') }))`
const LEAD = `(() => { const e = document.querySelector('#lead'); return { id: ${id}, name: e.querySelector('strong').textContent, tier: e.querySelector('.metal').textContent, rate: e.querySelector('.rate').textContent } })()`
const bare = v => percent(v).slice(0, -1)
// 候補席那一排該有的樣子：連手上的一起照勝率由低到高，沒資料的在最前面
const row = s => [mine(s).champion, ...s.bench].sort((a, b) => (a.winRate ?? -1) - (b.winRate ?? -1))
  .map(c => ({ id: c.id, tier: c.tier ?? '', rate: c.winRate == null ? '—' : bare(c.winRate), held: c.id === mine(s).championId, best: c.best }))

beforeEach(async () => { ready(); await size(1240) })

test('開局的兩三張卡：英雄、T 級、勝率都對，只有勝率最高的那張加框', async () => {
  await open('#/live', '.live')
  for (const name of ['兩張卡', '三張卡']) {
    const { cards } = STATES[name].state
    await show(name)
    assert.deepEqual(await js(CARDS), cards.map(c => ({ id: c.id, name: heroes[c.id].name, tier: c.tier, rate: percent(c.winRate), best: c.best })), name)
    assert.equal(cards.filter(c => c.best).length, 1, '範例裡只有一張最好')
  }
  const { state } = STATES.三張卡
  await push({ ...state, cards: state.cards.filter(c => c.best) })
  assert.deepEqual((await js(CARDS)).map(c => c.best), [false], '只有一張就沒有最高可言')
})

const MATES = `[...document.querySelectorAll('#mates .seat')].map(e => [e.querySelector('.seat-tier').textContent, e.querySelector('.seat-rate').textContent])`
const mates = s => s.teams[0].players.filter(p => !p.me).map(p => [p.champion?.tier ?? '', p.champion?.winRate == null ? '—' : percent(p.champion.winRate).slice(0, -1)])

test('挑卡片時卡片在最上面，隊友在下面，也看得到隊友拿了誰', async () => {
  for (const width of [460, 1280]) {
    await size(width)
    await open('#/live', '.live')
    await show('三張卡')
    assert.ok(await js(`document.querySelector('.deal').getBoundingClientRect().bottom <= Math.min(...[...document.querySelectorAll('#mates .seat')].filter(e => e.checkVisibility()).map(e => e.getBoundingClientRect().top))`), `${width} 寬`)
  }
  assert.deepEqual(await js(MATES), mates(STATES.三張卡.state))
})

test('選定後手上這位放最大；候補席由低到高，最好的那位加框', async () => {
  await open('#/live', '.live')
  for (const name of ['候補席', '換成最好', '候補席坐滿']) {
    const { state } = STATES[name] ?? RARE[name], me = mine(state).champion
    await show(name)
    assert.deepEqual(await js(LEAD), { id: me.id, name: heroes[me.id].name, tier: me.tier, rate: percent(me.winRate) })
    assert.deepEqual(await js(SEATS), row(state), name)
    assert.equal((await js(SEATS)).filter(s => s.best).length, 1, '一次只有一個最好')
    assert.deepEqual(await js(MATES), mates(state))
  }
  assert.ok(row(STATES.候補席.state)[0].tier === '' && STATES.候補席.state.teams[0].players.some(p => p.champion.tier == null), '範例裡要有沒資料的英雄')
  assert.doesNotMatch(await js(`document.querySelector('.live').innerText`), /T\?|null|undefined|NaN|(^|[^\d.])0(\.0)?%|備戰席/)
})

test('最配隊友的那張卡：掛上「最配隊友」、報讀也說得出來；只看勝率挑的不掛', async () => {
  const SEEN = `[...document.querySelectorAll('.deal-card')].map(e => [e.classList.contains('best'), e.querySelector('.fits')?.textContent ?? null, e.getAttribute('aria-label').split('，').at(-1)])`
  await open('#/live', '.live')
  await show('卡片裡有最配的')
  assert.deepEqual((await js(SEEN)).map(c => c.slice(0, 2)), [[false, null], [false, null], [true, '最配隊友']])
  assert.equal((await js(SEEN))[2][2], '最配現在的隊友')
  await show('三張卡')
  assert.deepEqual((await js(SEEN)).filter(c => c[0]).map(c => c.slice(1)), [[null, '這幾張裡最高']])
})

test('候補席裡最配隊友的那位：勝率比手上的低也框起來、不變暗；手上這位最配時只框手上的', async () => {
  const LOOK = `[...document.querySelectorAll('#bench .seat')].filter(e => e.classList.contains('best')).map(e => [${id}, getComputedStyle(e.querySelector('.seat-face')).opacity])`
  for (const width of [380, 460, 1280]) {
    await size(width)
    await open('#/live', '.live')
    await show('候補席有最配的')
    await wait(400)
    const { state } = RARE.候補席有最配的, [best] = state.bench.filter(c => c.fits)
    assert.ok(best.winRate < mine(state).champion.winRate, '範例裡最配的那位勝率要比手上的低')
    assert.deepEqual(await js(LOOK), [[best.id, '1']], `${width} 寬`)
    await show('手上就最配')
    assert.deepEqual(await js(LOOK), [[mine(state).championId, '1']], `${width} 寬`)
  }
})

test('隊友缺什麼：選卡片時和選完之後都看得到，指著說明是推估；不缺、開打後就收起來', async () => {
  const LACKS = `[...document.querySelectorAll('.lacks')].filter(e => e.checkVisibility()).map(e => e.innerText.replace(/\\s+/g, ' ').trim())`
  for (const width of [460, 1280]) {
    await size(width)
    await open('#/live', '.live')
    for (const [name, want] of [['卡片裡有最配的', ['隊友缺 前排']], ['候補席有最配的', ['隊友缺 魔法傷害、清線']], ['候補席', []], ['手上就最配', ['隊友缺 魔法傷害、清線']], ['對局', []]]) {
      await show(name)
      assert.deepEqual(await js(LACKS), want, `${width} 寬「${name}」`)
    }
    await show('候補席有最配的')
    assert.match(await hint('#bench .lacks'), /AramMeta 的台服陣容資料推估，不分高低分段/)
  }
})

test('候補席裡比手上弱的頭像變暗，比手上好的不變', async () => {
  for (const width of [380, 460, 1280]) {
    await size(width)
    await open('#/live', '.live')
    for (const name of ['候補席', '換成最好', '候補席坐滿']) {
      const all = row((STATES[name] ?? RARE[name]).state), at = all.findIndex(c => c.held)
      await show(name)
      await wait(400)   // 等變暗的過渡跑完
      assert.deepEqual(await js(`[...document.querySelectorAll('#bench .seat-face')].map(e => getComputedStyle(e).opacity < 1)`), all.map((c, i) => i < at), `${width} 寬「${name}」`)
    }
  }
})

test('選角途中的變化：候補席空了就收起來、認不得的英雄不會壞、進遊戲就換成對局的內容', async () => {
  const { state } = STATES.候補席
  await open('#/live', '.live')
  await show('候補席')
  await push({ ...state, bench: [{ id: 99999, name: null, tier: null, winRate: null, rank: null, best: false }] })
  assert.deepEqual((await js(SEATS)).map(s => [s.id, s.rate]), [[0, '—'], [mine(state).championId, bare(mine(state).champion.winRate)]])
  assert.equal(await js(`document.querySelectorAll('#bench a.seat').length`), 1, '沒有頁面可看的英雄不能點')
  assert.equal(await js(`document.querySelector('#bench span.seat').getAttribute('aria-label')`), '沒看過的英雄，這個版本還沒有統計')
  await push({ ...state, bench: [] })
  assert.equal(await js(`document.querySelector('#bench').checkVisibility()`), false)
  assert.equal((await js(LEAD)).id, mine(state).championId, '手上這位還在')
  await show('對局')
  assert.equal(await js(`document.querySelectorAll('.deal-card, .duel-name .tier').length`), 0, '打起來之後不再標英雄評級')
})

test('隊友的分數陸續進來時，卡片和候補席不重畫；候補席有變才換，留下來的還是同一個', async () => {
  await open('#/live', '.live')
  for (const [name, one] of [['三張卡', '.deal-card'], ['候補席', '#bench .seat']]) {
    await show(name)
    await js(`void (window.kept = [...document.querySelectorAll('${one}')])`)
    const next = structuredClone(STATES[name].state)
    next.teams[0].players[1].rating.score += 50
    await push(next)
    assert.ok(await js(`[...document.querySelectorAll('${one}')].every((e, i) => e === kept[i])`), name)
  }
  const next = structuredClone(STATES.候補席.state), gone = next.bench.shift()
  next.bench.push({ id: 1, name: '安妮', tier: 'T0', winRate: .6, rank: 1, best: true })
  await push(next)
  assert.deepEqual(await js(SEATS), row(next))
  assert.equal(await js(`[...document.querySelectorAll('#bench .seat')].filter(e => kept.includes(e)).length`), next.bench.length, `只有 ${gone.name} 換成安妮`)
})

test('點卡片、候補席、手上這位都直接進英雄頁，返回回到對局', async () => {
  for (const [name, spot] of [['三張卡', '.deal-card[href="#/champions/157"]'], ['候補席', '#bench [href="#/champions/157"]'], ['換成最好', '#lead']]) {
    view.give.live = STATES[name].state
    await open('#/live', spot)
    await click(spot)
    await until(`!!document.querySelector('.champion .back')`, '英雄頁')
    assert.equal(await js('location.hash'), '#/champions/157', name)
    assert.equal(await js(`document.querySelector('.back').textContent`), '返回對局')
    assert.equal(await js(`document.querySelector('.fact.main .tier').textContent`), 'T0')
    await click('.back')
    await until(`!!document.querySelector(${JSON.stringify(spot)})`, '回到對局頁')
    assert.equal(await js('location.hash'), '#/live')
  }
})

test('英雄排行榜一律 T0～T4，換海克斯的叫法只有海克斯跟著換', async () => {
  const want = (await read('ui/avg_champions.json')).champions.slice(0, 50).map(r => r.tier)
  const tiers = `[...document.querySelectorAll('.rt-name .tier')].map(e => e.textContent)`
  for (const [tierNames, names] of [['words', ['夯', '頂級', '人上人', 'NPC', '拉完了']], ['letters', ['S', 'A', 'B', 'C', 'D']]]) {
    await open('#/champions', '.rt-row', { tierNames })
    assert.deepEqual(await js(tiers), want)
    await open('#/augments', '.rt-row', { tierNames })
    assert.ok((await js(tiers)).every(t => names.includes(t)))
  }
})

test('設定頁的「選角顯示英雄評級」：照設定顯示，切換會存', async () => {
  const box = `document.querySelector('input[aria-label="選角顯示英雄評級"]')`
  await open('#/settings', '.set-row')
  assert.equal(await js(`${box}.checked`), true)
  assert.match(await hint('#set-overlaySelect strong'), /客戶端的選角畫面/)
  await click('input[aria-label="選角顯示英雄評級"]')
  await wait(100)
  assert.deepEqual(saved, [{ overlaySelect: false }])
  await open('#/settings', '.set-row', { overlaySelect: false })
  assert.equal(await js(`${box}.checked`), false)
})

test('設定頁：標自己該換誰、隊友換誰比較好、跟著對面換防禦裝預設都開；各自切換、各自會存', async () => {
  const box = name => `input[aria-label="${name}"]`, on = name => js(`document.querySelector('${box(name)}').checked`)
  const NAMES = { fitMine: '標出最配隊友的英雄', fitMates: '隊友換誰比較好', foeDamage: '跟著對面換防禦裝' }
  await open('#/settings', '.set-row')
  for (const key of Object.keys(NAMES)) {
    assert.equal(await on(NAMES[key]), true, NAMES[key])
    if (key === 'foeDamage') await tab('game')
    saved.length = 0
    await click(box(NAMES[key]))
    await wait(100)
    assert.deepEqual(saved, [{ [key]: false }])
  }
  assert.match(await hint('#set-fitMine strong'), /AramMeta 的台服陣容資料推估，不分高低分段/)
  assert.match(await hint('#set-fitMates strong'), /滑鼠移到隊友那一列才出現.*不會說他有沒有那位英雄/)
  assert.match(await hint('#set-foeDamage strong'), /不是統計出來的，所以寫的勝率不會變/)
})

test('整輪下來頁面沒有出錯', () => assert.deepEqual(errors, []))
