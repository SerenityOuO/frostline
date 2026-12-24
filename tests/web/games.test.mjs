// 自己的戰績：對局頁的那條線、戰績頁的數字、篩選、刪除與復原。記了什麼是主程式的事，這裡只看畫面和送出去的要求。
import { test, beforeEach } from 'node:test'
import assert from 'node:assert/strict'
import { read, view, errors, js, until, open, click, type, press, push, tell, size, wait, hint, fits } from './edge.mjs'
import { STATES, ready } from './states.mjs'

const FULL = await read('ui/games.json')
const q = JSON.stringify
const texts = selector => js(`[...document.querySelectorAll(${q(selector)})].filter(e => e.checkVisibility()).map(e => e.innerText.replace(/\\s+/g, ' ').trim())`)
const text = async selector => (await texts(selector))[0] ?? null
const give = (games, ended = null) => { view.give.games = { games, ended } }
const count = (key, value) => FULL.games.filter(g => g[key] === value)
const result = list => `${list.filter(g => g.result === 'win').length} 勝 ${list.filter(g => g.result === 'loss').length} 敗`
/** 假的主程式：刪除和復原真的會改清單，並記下網頁送來什麼 */
const serve = () => js(`{ window.asked = []; let games = ${q(view.give.games.games)}; const all = games, old = fetch
  window.fetch = (u, o) => { if (o?.method !== 'POST') return old(u, o)
    const { ids } = JSON.parse(o.body); asked.push([u.slice(5), ids])
    games = u.endsWith('remove') ? games.filter(g => !ids.includes(g.id)) : all.filter(g => ids.includes(g.id) || games.includes(g))
    return Promise.resolve(new Response(JSON.stringify({ games, ended: null }), { headers: { 'Content-Type': 'application/json' } })) } } void 0`)

beforeEach(async () => { ready(); view.ratings = false; view.give.live = STATES.待機.state; give(FULL.games); await size(1280, 860) })

test('對局頁：沒在打的時候看得到最近幾場，贏的在線上、輸的在線下；選角和對局中不出現，沒有紀錄也不出現', async () => {
  await open('#/live', '#recent .beat')
  assert.equal(await js(`document.querySelector('#recent').checkVisibility()`), true)
  const spots = await js(`(() => { const line = document.querySelector('.trail'), middle = line.getBoundingClientRect().top + line.offsetHeight / 2
    return [...line.querySelectorAll('.beat')].map(b => { const f = b.querySelector('.beat-face').getBoundingClientRect(); return [b.dataset.result, Math.sign(Math.round((f.top + f.bottom) / 2 - middle))] }) })()`)
  const shown = FULL.games.filter(g => g.result !== 'remake')
  assert.deepEqual(spots, shown.map(g => [g.result ?? '', { win: -1, loss: 1 }[g.result] ?? 0]), '重開的不畫，不知道輸贏的壓在線上')
  for (const [name, seen] of [['三張卡', false], ['候補席', false], ['載入', false], ['對局', false], ['結束', true], ['待機', true]]) {
    await push(STATES[name].state)
    await until(`document.querySelector('#recent').checkVisibility() === ${seen}`, `${name} ${seen ? '要' : '不'}出現`)
  }
  for (const none of [[], FULL.games.filter(g => g.result === 'remake')]) {
    give(none)
    await open('#/live', '.live')
    await wait(200)
    assert.equal(await js(`document.querySelector('#recent').checkVisibility()`), false, `${none.length} 場重開的`)
  }
})

test('對局頁：打完時標題寫贏了或輸了，不知道就照舊；晚一點才知道也會換上', async () => {
  for (const [outcome, title] of [['win', '贏了'], ['loss', '輸了'], ['remake', '打完了'], [null, '打完了']]) {
    give([{ ...FULL.games[0], result: outcome }, ...FULL.games.slice(1)], FULL.games[0].id)
    await open('#/live', '#recent .beat')
    await push(STATES.結束.state)
    await until(`document.querySelector('.live h1').textContent === ${q(title)}`, `${outcome}：${title}`)
  }
  give([{ ...FULL.games[0], result: 'win' }], FULL.games[0].id)
  await tell('games')
  await until(`document.querySelector('.live h1').textContent === '贏了'`, '主程式說有新的')
})

test('從對局頁進去：按標題看全部，按頭像直接到那一場；返回都回到對局', async () => {
  await size(460, 820)
  await open('#/live', '#recent .beat')
  await click('#recent h2 a')
  await until(`document.body.dataset.page === '/games'`, '戰績頁')
  assert.equal(await text('.games-total'), result(FULL.games))
  await js('history.back()')
  await until(`document.body.dataset.page === '/live' && document.querySelectorAll('#recent .beat').length`, '回到對局')
  const target = FULL.games.filter(g => g.result !== 'remake')[7]
  await js(`document.querySelectorAll('#recent .beat')[7].click()`)
  await until(`document.body.dataset.page === '/games' && (() => { const r = document.querySelector('#game-${target.id}')?.getBoundingClientRect(); return r && r.top > 0 && r.bottom < innerHeight })()`, '捲到那一場')
  await js('history.back()')
  await until(`document.body.dataset.page === '/live'`, '回到對局')
})

test('從搜尋進去：打「戰績」或「輸贏」都直接到，返回不是搜尋', async () => {
  for (const word of ['戰績', '輸贏']) {
    await open('#/champions', '.rt-row')
    await click('.find')
    await until(`!!document.querySelector('.finder[open]')`, '搜尋')
    await type('#q', word)
    await until(`document.querySelector('.find-row')?.innerText.includes('戰績')`, `${word} 找得到`)
    await click('.find-row')
    await until(`document.body.dataset.page === '/games'`, '戰績頁')
    assert.deepEqual(await js(`[document.querySelector('.finder').open, history.state.from ?? null]`), [false, null], '搜尋收掉，也不帶「返回搜尋」')
    await js('history.back()')
    await until(`!!document.querySelector('.rt-row')`, '回到原本那一頁')
  }
})

test('戰績頁：總數、每位英雄、每一派都和紀錄對得上；重開的和不知道輸贏的不算；不到 30 場不寫勝率', async () => {
  const [champions, styles] = await Promise.all([read('aramkit/res-champions.json'), read('aramkit/res-archetypes.json')])
  await open('#/games', '.games .game')
  assert.equal(await text('.games-total'), result(FULL.games))
  for (const [at, key, name] of [[1, 'champion', id => champions[id].name], [2, 'style', id => styles[id].name]]) {
    await js(`document.querySelectorAll('.tally')[${at - 1}].querySelector('.more:not([hidden])')?.click()`)
    const rows = await js(`[...document.querySelectorAll('.tally')[${at - 1}].querySelectorAll('.tally-row')].map(r => [r.querySelector('.tally-name').textContent, r.querySelector('.tally-say').textContent, +r.querySelector('.won').style.getPropertyValue('--n'), +r.querySelector('.lost').style.getPropertyValue('--n')])`)
    const real = FULL.games.filter(g => g[key] && g.result !== 'remake'), keys = [...new Set(real.map(g => g[key]))]
    assert.equal(rows.length, keys.length, key)
    for (const id of keys) {
      const list = real.filter(g => g[key] === id), [won, lost] = ['win', 'loss'].map(r => list.filter(g => g.result === r).length)
      assert.deepEqual(rows.find(r => r[0] === name(id)), [name(id), result(list), won, lost])
    }
  }
  const many = Array.from({ length: 30 }, (_, i) => ({ ...FULL.games[0], id: 1000 + i, at: FULL.games[0].at - i * 1e6, result: i % 3 ? 'win' : 'loss' }))
  give(many)
  await open('#/games', '.games .game')
  assert.deepEqual((await texts('.tally-say')).map(t => t.replace(/敗 ?/, '敗 ')), ['20 勝 10 敗 67%', '20 勝 10 敗 67%'], '滿 30 場才寫')
})

test('戰績頁：按一位英雄或一派，整頁只看那些場次；再按一次放開', async () => {
  await open('#/games', '.games .game')
  const id = FULL.games[0].champion, mine = count('champion', id)
  await click('.tally-row')
  assert.equal(await text('.games-total'), result(mine))
  assert.deepEqual((await texts('.game')).length, mine.length)
  assert.equal(await js(`document.querySelectorAll('.trail .beat').length`), mine.filter(g => g.result !== 'remake').length)
  const ways = new Set(mine.filter(g => g.style && g.result !== 'remake').map(g => g.style))
  assert.equal(await js(`document.querySelectorAll('.tally')[1].querySelectorAll('.tally-row').length`), ways.size, '流派只剩他走過的')
  assert.equal(await js(`document.querySelector('.tally-row').getAttribute('aria-pressed')`), 'true')
  await click('.tally-row')
  assert.equal(await text('.games-total'), result(FULL.games))
})

test('刪除一場：數字跟著變、位置不動，能復原；鍵盤也到得了「刪除」', async () => {
  await size(460, 820)
  await open('#/games', '.games .game')
  await serve()
  const [first] = FULL.games
  await js(`document.querySelector('#game-${first.id} .game-drop').focus()`)
  assert.equal(await js(`getComputedStyle(document.activeElement).opacity`), '1', '鍵盤停在上面就看得到')
  const top = await js(`document.querySelector('#outlet').scrollTop`)
  await js(`document.activeElement.click()`)
  await until(`!!document.querySelector('.game.dropped')`, '刪掉了')
  assert.deepEqual(await js('asked'), [['games/remove', [first.id]]])
  assert.equal(await text('.games-total'), result(FULL.games.slice(1)))
  assert.deepEqual(await js(`[document.activeElement.textContent, document.querySelector('#outlet').scrollTop]`), ['復原', top], '停在復原，畫面沒有跳')
  await click('.game.dropped .textlink')
  await until(`!document.querySelector('.game.dropped')`, '復原')
  assert.deepEqual((await js('asked'))[1], ['games/restore', [first.id]])
  assert.equal(await text('.games-total'), result(FULL.games))
})

test('全部清除：要按兩次；清掉後也能復原；離開再回來就只剩空的', async () => {
  await open('#/games', '.games .game')
  await serve()
  await click('.games-clear')
  assert.equal(await text('.games-clear'), `確定清掉全部 ${FULL.games.length} 場`)
  assert.deepEqual(await js('asked'), [], '按一次還不會刪')
  await click('.games-clear')
  await until(`document.querySelector('.games').classList.contains('bare')`, '清掉了')
  assert.deepEqual((await js('asked'))[0], ['games/remove', FULL.games.map(g => g.id)])
  assert.match(await text('.games-none'), new RegExp(`清掉了 ${FULL.games.length} 場 ?復原`))
  assert.equal(await js(`[...document.querySelectorAll('.game, .tally-row, .games-clear')].some(e => e.checkVisibility())`), false, '沒有剩下的')
  await click('.games-none .textlink')
  await until(`!document.querySelector('.games').classList.contains('bare')`, '復原')
  assert.equal(await text('.games-total'), result(FULL.games))
  give([])
  await open('#/games', '.games-none')
  assert.equal(await text('.games-none'), '打完一場，就會記在這條線上。')
})

test('打完一場：開著的戰績頁自己補上；流派晚一點才知道，線上和清單都會換', async () => {
  give(FULL.games.slice(1))
  await open('#/games', '.games .game')
  const [first] = FULL.games, name = (await read('aramkit/res-champions.json'))[first.champion].name, style = (await read('aramkit/res-archetypes.json'))[first.style].name
  give([{ ...first, style: null }, ...FULL.games.slice(1)])
  await tell('games')
  await until(`!!document.querySelector('#game-${first.id}')`, '多一場')
  assert.doesNotMatch(await hint('.trail .beat'), new RegExp(style))
  give(FULL.games)
  await tell('games')
  await until(`document.querySelector('#game-${first.id} small').textContent === ${q(style)}`, '補上流派')
  assert.match(await hint('.trail .beat'), new RegExp(`${name}\\s+${style}`))
})

test('各種寬度都不會疊字、不會超出畫面；資料缺一塊時照樣看得到', async () => {
  await fits([['live', '#/games', '.games .game'], ['live', '#/live', '#recent .beat']])
  give([{ id: 1, at: FULL.games[0].at, length: null, champion: 999999, style: 'nobody', augments: [999999], items: [999999], result: null }])
  await open('#/games', '.games .game')
  assert.doesNotMatch(await js(`document.querySelector('.games').innerText`), /null|undefined|NaN|\[object/)
  assert.deepEqual(errors, [])
})
