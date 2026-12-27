// 自己的戰績：對局頁的那條線、戰績頁的數字、篩選和點開、設定頁的清除與還原。記了什麼是主程式的事，這裡只看畫面和送出去的要求。
import { test, beforeEach } from 'node:test'
import assert from 'node:assert/strict'
import { read, view, errors, js, until, open, click, type, press, push, tell, size, wait, hint, fits, spread, squeezed } from './edge.mjs'
import { STATES, ready } from './states.mjs'

const FULL = await read('ui/games.json')
const [champions, augments, styles] = await Promise.all(['champions', 'augments', 'archetypes'].map(n => read(`aramkit/res-${n}.json`)))
const q = JSON.stringify
const texts = selector => js(`[...document.querySelectorAll(${q(selector)})].filter(e => e.checkVisibility()).map(e => e.innerText.replace(/\\s+/g, ' ').trim())`)
const text = async selector => (await texts(selector))[0] ?? null
const give = (games, ended = null) => { view.give.games = { games, ended } }
const won = list => list.filter(g => g.result === 'win').length, lost = list => list.filter(g => g.result === 'loss').length
const result = list => `${won(list)} 勝 ${lost(list)} 敗`
const played = list => list.filter(g => g.result === 'win' || g.result === 'loss')
const last20 = list => played(list).slice(0, 20)
/** 假的主程式：刪除和復原真的會改清單，並記下網頁送來什麼 */
const serve = () => js(`{ window.asked = []; let games = ${q(view.give.games.games)}; const all = games, old = fetch
  window.fetch = (u, o) => { if (o?.method !== 'POST') return old(u, o)
    const { ids } = JSON.parse(o.body); asked.push([u.slice(5), ids])
    games = u.endsWith('remove') ? games.filter(g => !ids.includes(g.id)) : all.filter(g => ids.includes(g.id) || games.includes(g))
    return Promise.resolve(new Response(JSON.stringify({ games, ended: null }), { headers: { 'Content-Type': 'application/json' } })) } } void 0`)

/** 戰績頁看「近 20 場」還是「全部」：1 或 2 */
const range = at => click(`.form .seg label:nth-of-type(${at})`)
const chosen = () => text('.form .seg input:checked + label')

beforeEach(async () => { await js(`{ try { localStorage.removeItem('games') } catch {} } void 0`); ready(); view.ratings = false; view.give.live = STATES.待機.state; give(FULL.games); await size(1280, 860) })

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
  assert.equal(await text('.games-total'), result(last20(FULL.games)))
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

const names = g => [champions[g.champion].name, ...g.augments.map(a => augments[a].name)]
const shown = () => js(`[...document.querySelectorAll('.game')].map(e => +e.id.slice(5))`)
const ids = list => list.map(g => g.id)

test('戰績頁最上面：近 20 場的勝率、平均 KDA、正在幾連勝；小視窗才有個人紀錄，從全部場次裡找，按了直接到那一場', async () => {
  await open('#/games', '.games .game')
  const recent = last20(FULL.games), sum = key => recent.reduce((n, g) => n + (g.score?.[key] ?? 0), 0)
  assert.deepEqual(await texts('.form .seg input:checked + label, .form-rate, .form-say p:last-child span'), ['近 20 場', `${Math.round(won(recent) / 20 * 100)} %`, result(recent), `KDA ${((sum('kills') + sum('assists')) / sum('deaths')).toFixed(2)}`])
  assert.equal(await js(`document.querySelectorAll('.trail .beat').length`), 20)
  const streak = played(FULL.games).findIndex(g => g.result !== FULL.games[0].result)
  assert.equal(await text('.beat-run'), `${streak} 連勝`)
  assert.deepEqual(await texts('.record'), [], '大視窗的在「成就」')

  await size(460, 860)
  await open('#/games', '.games .game')
  const best = key => FULL.games.filter(g => g.score && g.result !== 'remake').reduce((a, g) => g.score[key] > a.score[key] ? g : a)
  let run = 0, most = 0
  for (const g of played(FULL.games)) { run = g.result === 'win' ? run + 1 : 0; most = Math.max(most, run) }
  const damage = best('damage'), kills = best('kills'), penta = FULL.games.find(g => g.score?.pentas)
  assert.deepEqual(await texts('.record'), [`${damage.score.damage.toLocaleString('en-US')} 最高傷害`, `${kills.score.kills} 最多擊殺`, '1 次 五殺', `${most} 場 最長連勝`])
  for (const [at, g] of [[1, damage], [3, penta]]) {
    await click(`.record:nth-child(${at})`)
    await until(`(() => { const r = document.querySelector('#game-${g.id}')?.getBoundingClientRect(); return r && r.top > 0 && r.bottom < innerHeight })()`, '捲到那一場')
  }
  give(FULL.games.map(g => ({ ...g, score: g.score && { ...g.score, pentas: 0 } })))
  await open('#/games', '.games .game')
  assert.deepEqual(await js(`(() => { const b = document.querySelectorAll('.record')[2]; return [b.innerText.replace(/\\s+/g, ' '), b.disabled] })()`), ['0 次 五殺', true], '沒有五殺就沒有地方可以跳')
})

test('常玩的英雄、海克斯勝率：和紀錄對得上，重開的和不知道輸贏的不算；只選過一次的海克斯不排，不到 10 場不寫勝率', async () => {
  await size(460, 860)   // 小視窗的「全部」是在原地展開
  await open('#/games', '.games .game')
  await range(2)
  const block = async at => {
    await js(`document.querySelectorAll('.favs-block')[${at}].querySelector('.more:not([hidden])')?.click()`)
    return js(`[...document.querySelectorAll('.favs-block')[${at}].querySelectorAll('.fav')].map(r => [r.querySelector('.fav-name').textContent, r.querySelector('.fav-say').textContent, +r.querySelector('.won').style.flexGrow, +r.querySelector('.lost').style.flexGrow])`)
  }
  const real = played(FULL.games), count = (id, has) => { const list = real.filter(g => has(g).includes(id)); return { id, list, won: won(list), lost: lost(list) } }
  const groups = has => [...new Set(real.flatMap(has))].map(id => count(id, has)), row = table => g => [table[g.id].name, result(g.list), g.won, g.lost]
  const heroes = await block(0), hexes = await block(1), sorted = rows => rows.toSorted((a, b) => a[0].localeCompare(b[0]))
  assert.deepEqual(sorted(heroes), sorted(groups(g => [g.champion]).map(row(champions))))
  assert.deepEqual(heroes.map(r => r[2] + r[3]), heroes.map(r => r[2] + r[3]).toSorted((a, b) => b - a), '打最多場的在前面')
  assert.deepEqual(sorted(hexes), sorted(groups(g => g.augments).filter(g => g.list.length >= 2).map(row(augments))))
  const luck = hexes.map(([, , w, l]) => (w + 1) / (w + l + 2))
  assert.deepEqual(luck, luck.toSorted((a, b) => b - a), '贏得多的在前面')

  give(Array.from({ length: 30 }, (_, i) => ({ ...FULL.games[0], id: 1000 + i, at: FULL.games[0].at - i * 1e6, result: i % 3 ? 'win' : 'loss' })))
  await open('#/games', '.games .game')
  assert.deepEqual([...new Set(await texts('.fav-say'))], ['67%，30 場'], '滿 10 場才寫')
})

test('篩選：輸贏、英雄、海克斯都能找，打一部分也可以；按圖示就是替你打字，再按一次放開；一場都沒有會說', async () => {
  await size(460, 860)   // 大視窗按英雄是去看他的分析（career.test.mjs）
  await open('#/games', '.games .game')
  const [first] = FULL.games, name = champions[first.champion].name, hex = augments[first.augments[0]].name
  const rows = list => ids(list).slice(0, 20)
  await range(2)
  assert.deepEqual(await shown(), rows(FULL.games), '一次 20 場')
  await click('.games > .more')
  assert.equal((await shown()).length, FULL.games.length)

  await click('.games-bar .seg label:nth-of-type(3)')
  assert.deepEqual(await shown(), rows(FULL.games.filter(g => g.result === 'loss')))
  assert.equal(await text('.games-met'), `${lost(FULL.games)} 場`)
  await click('.games-bar .seg label:nth-of-type(1)')

  await click('.fav')   // 最常玩的
  const favorite = await text('.fav[aria-pressed="true"] .fav-name'), his = FULL.games.filter(g => champions[g.champion].name === favorite)
  assert.equal(await js(`document.querySelector('.games-bar .field input').value`), favorite)
  assert.deepEqual([await shown(), await text('.games-met')], [rows(his), `${his.length} 場，${result(his)}`])
  assert.equal(await text('.games-total'), result(played(FULL.games)), '最上面還是全部')
  await click('.fav[aria-pressed="true"]')
  assert.deepEqual([await shown(), await js(`document.querySelectorAll('.fav[aria-pressed="true"]').length`)], [rows(FULL.games), 0])

  for (const word of [name, hex, hex.slice(0, 2)]) {
    await js(`(() => { const i = document.querySelector('.games-bar .field input'); i.value = ''; i.dispatchEvent(new Event('input', { bubbles: true })) })()`)
    await type('.games-bar .field input', word)
    const whole = names(first).includes(word), want = rows(FULL.games.filter(g => names(g).some(n => whole ? n === word : n.includes(word))))
    await until(`JSON.stringify([...document.querySelectorAll('.game')].map(e => +e.id.slice(5))) === ${q(q(want))}`, word)
  }
  await type('.games-bar .field input', '不存在')
  await until(`!document.querySelector('.game')`, '沒有符合的')
  assert.deepEqual([await text('.games-none'), await text('.games-met')], ['沒有這樣的場次。', ''])
  await click('.record')   // 跳到某一場時，篩掉了就先放開
  await until(`document.querySelectorAll('.game').length >= 20`, '放開篩選')
  assert.equal(await js(`document.querySelector('.games-bar .field input').value`), '')
})

test('一場一列：輸贏、KDA、傷害占整隊幾成、特別的地方都和紀錄一樣；沒讀到的留空白', async () => {
  const fresh = { ...FULL.games[0], id: 6e9, at: Date.now() - 15e5, length: 1200, result: null, score: null }
  give([fresh, ...FULL.games])
  await open('#/games', '.games .game')
  await click('.games > .more')
  const rows = await js(`[...document.querySelectorAll('.game')].map(e => { const t = s => e.querySelector(s)?.innerText.replace(/\\s+/g, ' ').trim() ?? ''; return [+e.id.slice(5), e.dataset.result, t('.game-over b'), t('.game-kda'), t('.game-dealt'), t('.game-marks')] })`)
  assert.equal(rows.length, FULL.games.length + 1)
  const says = { damage: '傷害最高', taken: '最能扛', healed: '補血最多', held: '控場最久', towers: '拆塔最多' }
  for (const g of [fresh, ...FULL.games]) {
    const [, result, over, kda, dealt, marks] = rows.find(r => r[0] === g.id), s = g.score
    assert.equal(result, g.result ?? '')
    assert.equal(over, { win: '勝利', loss: '失敗', remake: '重開' }[g.result] ?? (g === fresh ? '結算中' : '沒紀錄'))
    if (!s) { assert.deepEqual([kda, dealt, marks], ['', '', ''], `${g.id} 沒讀到`); continue }
    assert.equal(kda, `${s.kills}/${s.deaths}/${s.assists} KDA ${((s.kills + s.assists) / Math.max(1, s.deaths)).toFixed(2)}`)
    assert.match(dealt, new RegExp(` ${Math.round(s.damage / s.teamDamage * 100)}%$`))
    if (g.result === 'remake') { assert.equal(marks, '', '重開的沒有什麼好說的'); continue }
    if (s.pentas) assert.match(marks, /^五殺/)
    else if (s.quadras) assert.match(marks, /^四殺/)
    for (const [key, word] of Object.entries(says)) if (!s.best.includes(key)) assert.doesNotMatch(marks, new RegExp(word), `${g.id} 沒有${word}`)
    if (!s.pentas && !s.quadras) for (const key of s.best.slice(0, 2)) assert.match(marks, new RegExp(says[key]))
  }
})

test('點開：自己的傷害怎麼來的、兩隊十個人的數字；問過就不再問；再按一次收起來，用鍵盤也可以', async () => {
  await open('#/games', '.games .game')
  const [first] = FULL.games, { me, fighters } = await read(`ui/games_${first.id}.json`), row = `#game-${first.id}`, num = v => v.toLocaleString('en-US'), s = first.score
  view.asked.length = 0
  await click(`${row} .game-head`)
  await until(`!!document.querySelector('${row} .teams')`, '點開')
  assert.equal(await js(`document.querySelector('${row} .game-head').getAttribute('aria-expanded')`), 'true')
  assert.deepEqual(await texts(`${row} .mine-dealt li b`), [s.physical, s.magic, s.pure].map(num))
  assert.deepEqual(await texts(`${row} .mine-rest dd`), [num(s.taken), num(s.healed), `${s.held} 秒`, num(s.towers), num(s.gold)])
  const side = blue => fighters.filter(p => p.blue === blue).toSorted((a, b) => b.damage - a.damage), mine = fighters[me]
  const teams = await js(`[...document.querySelectorAll('${row} .team')].map(t => [t.dataset.result, t.querySelector('header').innerText.replace(/\\s+/g, ' ').trim(), [...t.querySelectorAll('.mate')].map(m => [m.querySelector('.mate-name').textContent, m.querySelector('.mate-kda').innerText.replace(/\\s+/g, ''), m.querySelector('.mate-dealt .num').textContent, m.querySelectorAll('.loadout-augs .aug').length, m.querySelectorAll('.loadout-items > *').length])])`)
  const said = (people, [result, word]) => [result, `${word} ${['kills', 'deaths', 'assists'].map(k => people.reduce((n, p) => n + p[k], 0)).join('/')}`,
    people.map(p => [champions[p.champion].name, `${p.kills}/${p.deaths}/${p.assists}`, num(p.damage), p.augments.filter(a => augments[a]).length, p.items.length])]
  assert.deepEqual(teams, [said(side(mine.blue), ['win', '勝利']), said(side(!mine.blue), ['loss', '失敗'])], '自己那隊在上面，傷害高的在前面')
  assert.deepEqual(await texts(`${row} .mate.me .mate-name`), [champions[first.champion].name])
  assert.ok(fighters.some(p => p.items.includes(2421)))
  assert.equal(await js(`document.querySelectorAll('${row} .missing').length`), 0, '用過的護腕號碼會變，照樣認得')
  assert.doesNotMatch(await js(`document.querySelector('${row}').innerText`), /null|undefined|NaN|\[object/)
  await js(`document.querySelector('${row} .game-head').focus()`)
  await press('Enter', 13, { text: '\r' })
  await until(`!document.querySelector('${row} .game-more')`, '收起來')
  assert.equal(await js(`document.querySelector('${row} .game-head').getAttribute('aria-expanded')`), 'false')
  await press('Enter', 13, { text: '\r' })
  await until(`!!document.querySelector('${row} .teams')`, '再打開')
  assert.equal(view.asked.filter(p => p === `games/${first.id}`).length, 1, '問一次就好')

  const remade = FULL.games.find(g => g.result === 'remake')
  await click(`#game-${remade.id} .game-head`)
  await until(`!!document.querySelector('#game-${remade.id} .teams')`, '重開的也點得開')
  assert.deepEqual(await texts(`#game-${remade.id} .team header b`), ['我方', '對方'], '重開的沒有輸贏')
  await click(`#game-${FULL.games[1].id} .game-head`)
  await until(`!!document.querySelector('#game-${FULL.games[1].id} .game-more')`, '兩隊的沒讀到')
  assert.match(await text(`#game-${FULL.games[1].id} .game-wait`), /還沒讀到兩隊的資料/)
})

test('點開的時候還在結算：先說在等，資料一到就補上，不會自己收起來，鍵盤也還停在那裡', async () => {
  const [first, ...rest] = FULL.games, now = { ...first, at: Date.now() - 15e5 }, row = `#game-${first.id}`
  give([{ ...now, result: null, score: null }, ...rest])
  await open('#/games', '.games .game')
  await click(`${row} .game-head`)
  await until(`!!document.querySelector('${row} .game-wait')`, '在等')
  assert.match(await text(`${row} .game-wait`), /^正在等/)
  await js(`document.querySelector('${row} .game-head').focus()`)
  give([now, ...rest])
  await tell('games')
  await until(`!!document.querySelector('${row} .teams')`, '補上兩隊')
  assert.deepEqual(await js(`[document.querySelector('${row}').dataset.result, document.querySelectorAll('${row} .game-more').length, document.activeElement === document.querySelector('${row} .game-head')]`), ['win', 1, true])
  assert.equal(await text('.beat-run'), `${played([now, ...rest]).findIndex(g => g.result !== 'win')} 連勝`)
})

test('戰績頁沒有刪除和清除；從搜尋打「清除」直接到設定頁那一列', async () => {
  await open('#/games', '.games .game')
  await click('.game-head')
  await until(`!!document.querySelector('.teams')`, '點開')
  assert.doesNotMatch(await js(`document.querySelector('.games').textContent`), /刪除|清除|復原/, '點開也沒有')
  await click('.find')
  await until(`!!document.querySelector('.finder[open]')`, '搜尋')
  await type('#q', '清除戰績')
  await until(`document.querySelector('.find-row')?.innerText.includes('清除戰績')`, '找得到')
  await click('.find-row')
  await until(`document.body.dataset.page === '/settings' && (() => { const r = document.querySelector('#set-games')?.getBoundingClientRect(); return r && r.top > 0 && r.bottom < innerHeight })()`, '捲到那一列')
})

test('設定頁刪一場：清單少那一場，能還原；戰績頁也跟著少', async () => {
  await size(460, 820)
  await open('#/settings', '#set-games')
  await serve()
  const rows = () => js(`document.querySelectorAll('.wipe-row').length`), [first] = FULL.games, shown = Math.min(20, FULL.games.length)
  assert.equal(await js(`document.querySelector('.wipe-row').checkVisibility()`), false, '平常收著')
  await click('#games .fold summary')
  assert.equal(await rows(), shown)
  await click('.wipe-row .textlink')
  await until(`!!document.querySelector('.undo')`, '可以還原')
  assert.deepEqual(await js('asked'), [['games/remove', [first.id]]])
  assert.equal(await rows(), Math.min(20, FULL.games.length - 1))
  await click('.undo .btn')
  await until(`asked.length === 2`, '還原')
  assert.deepEqual((await js('asked'))[1], ['games/restore', [first.id]])
  await until(`document.querySelectorAll('.wipe-row').length === ${shown}`, '回到清單')
})

test('設定頁全部清除：要按兩次；清掉後也能還原；沒有紀錄時按不了', async () => {
  await open('#/settings', '#set-games')
  await serve()
  await click('#set-games .btn')
  assert.equal(await text('#set-games .btn'), `確定清掉全部 ${FULL.games.length} 場`)
  assert.deepEqual(await js('asked'), [], '按一次還不會刪')
  await click('#set-games .btn')
  await until(`!!document.querySelector('.undo')`, '清掉了')
  assert.deepEqual((await js('asked'))[0], ['games/remove', FULL.games.map(g => g.id)])
  assert.equal(await js(`document.querySelector('#set-games .btn').disabled`), true)
  await click('.undo .btn')
  await until(`!document.querySelector('#set-games .btn').disabled`, '還原')
  assert.equal(await text('#set-games .btn'), '全部清除')
  give([])
  await open('#/settings', '#set-games')
  assert.deepEqual(await js(`[document.querySelector('#set-games .btn').disabled, document.querySelector('#games .fold').checkVisibility()]`), [true, false])
  await open('#/games', '.games-none')
  assert.equal(await text('.games-none'), '打完一場，就會記在這條線上。')
  assert.equal(await js(`[...document.querySelectorAll('.game, .fav, .record, .games-bar, .form-say')].some(e => e.checkVisibility())`), false, '沒有打過就只有那條線')
})

test('打完一場：開著的戰績頁自己補上；流派晚一點才知道，線上和清單都會換', async () => {
  give(FULL.games.slice(1))
  await open('#/games', '.games .game')
  const [first] = FULL.games, name = champions[first.champion].name, style = styles[first.style].name
  give([{ ...first, style: null }, ...FULL.games.slice(1)])
  await tell('games')
  await until(`!!document.querySelector('#game-${first.id}')`, '多一場')
  assert.doesNotMatch(await hint('.trail .beat'), new RegExp(style))
  give(FULL.games)
  await tell('games')
  await until(`document.querySelector('#game-${first.id} .game-name').textContent === ${q(name + style)}`, '補上流派')
  assert.match(await hint('.trail .beat'), new RegExp(`${name}\\s+${style}`))
})

test('各種寬度都不會疊字、不會超出畫面；資料缺一塊時照樣看得到', async () => {
  await fits([['live', '#/games', '.games .game'], ['live', '#/live', '#recent .beat'], ['live', '#/settings', '#set-games']])
  give([{ id: 1, at: FULL.games[0].at, length: null, champion: 999999, style: 'nobody', augments: [999999], items: [999999], result: null, score: null }])
  await open('#/games', '.games .game')
  await click('.game-head')
  await until(`!!document.querySelector('.game-more')`, '點開')
  assert.doesNotMatch(await js(`document.querySelector('.games').innerText`), /null|undefined|NaN|\[object/)
  assert.deepEqual(errors, [])
})

test('點開以後，各種寬度都不會疊字、不會超出畫面', async () => {
  const bad = []
  try {
    await spread([360, 420, 460, 760, 899, 900, 1040, 1199, 1280, 1440, 1699, 1700, 1995], async width => {
      await size(width)
      await open('#/games', '.games .game')
      await js(`document.querySelector('.game-head').click()`)
      await until(`!!document.querySelector('.teams')`, '點開')
      for (const b of await squeezed()) bad.push(`${width} 寬 ${b}`)
      const broken = await js(`[...document.querySelectorAll('.loadout-items')].filter(e => new Set([...e.children].map(c => c.offsetTop)).size > 1).length`)
      if (broken) bad.push(`${width} 寬有 ${broken} 排裝備掉到下一行`)
    })
  } finally { await size(1240) }
  assert.deepEqual(bad, [])
})

test('近 20 場和全部：勝率、KDA、那條線、英雄、海克斯和清單一起換；個人紀錄一直看全部；選過會記住；不到 20 場不用選。三種視窗大小都按得到', async () => {
  const kda = list => { const sum = key => list.reduce((n, g) => n + (g.score?.[key] ?? 0), 0); return `KDA ${((sum('kills') + sum('assists')) / sum('deaths')).toFixed(2)}` }
  const all = played(FULL.games), near = FULL.games.slice(0, FULL.games.indexOf(all[19]) + 1)
  const top = () => texts('.form-rate, .form-say p:last-child span')
  const says = list => [`${Math.round(won(list) / played(list).length * 100)} %`, result(list), kda(list)]
  const often = async list => { const [name, say] = await js(`['.fav-name', '.fav-say'].map(s => document.querySelector('.fav ' + s).textContent)`); return say === result(list.filter(g => champions[g.champion].name === name)) }
  for (const [width, height] of [[1280, 860], [2194, 1186], [460, 860]]) {
    await js(`localStorage.removeItem('games')`)
    await size(width, height)
    await open('#/games', '.games .game')
    const records = await texts('.record')
    assert.deepEqual([await chosen(), await top(), await shown()], ['近 20 場', says(all.slice(0, 20)), ids(near)], `${width} 寬：近 20 場`)
    assert.ok(await often(near), `${width} 寬：英雄只算近 20 場`)
    assert.equal(await text('.games > .more'), `看更早的 ${FULL.games.length - near.length} 場`)
    await range(2)
    assert.deepEqual([await chosen(), await top(), await texts('.record')], [`全部 ${all.length} 場`, says(all), records], `${width} 寬：全部`)
    assert.ok(await often(FULL.games), `${width} 寬：英雄算全部`)
    assert.match(await text('.form .trail:not([hidden]) .beat-run'), /連[勝敗]$/)
    assert.deepEqual(await squeezed(), [], `${width} 寬`)
    await open('#/games', '.games .game')
    assert.equal(await chosen(), `全部 ${all.length} 場`, '記得上次選的')
    await range(1)
    await click('.games > .more')
    assert.deepEqual([await chosen(), await shown()], [`全部 ${all.length} 場`, ids(FULL.games)], '往更早的看，就換成全部')
  }
  give(all.slice(0, 20))
  await open('#/games', '.games .game')
  assert.deepEqual([await js(`document.querySelector('.form .seg').checkVisibility()`), await text('.form h2')], [false, '近 20 場'])
})

test('戰績頁：認不出是哪個帳號打的才問；一次全答或一場一場答，答錯了還原得回來；還在認的時候說一聲，都認好了整塊不見', async () => {
  const [a, b, c, ...rest] = FULL.games
  const offer = (games, unsure, asking = 0) => { view.give.games = { games, ended: null, unsure, asking } }
  offer(FULL.games, [])
  await open('#/games', '.game')
  assert.equal(await js(`document.querySelector('.whose').checkVisibility()`), false, '平常不出現')

  offer(rest, [], 3)
  await tell('games')
  await until(`document.querySelector('.whose').checkVisibility()`, '還在認')
  assert.match(await text('.whose-ask'), /還有 3 場在認/)
  assert.equal((await texts('.whose button')).length, 0, '還在認，沒有東西要答')

  offer(rest, [a, b, c])
  await tell('games')
  await until(`document.querySelector('.whose-all').checkVisibility()`, '要問了')
  await js(`{ window.asked = []; let games = ${q(rest)}, unsure = ${q([a, b, c])}; const all = ${q(FULL.games)}, first = unsure, old = fetch
    window.fetch = (u, o) => { if (o?.method !== 'POST') return old(u, o)
      const { ids } = JSON.parse(o.body), what = u.split('/').pop(), hit = g => ids.includes(g.id); asked.push([what, ids])
      const mine = new Set(games.map(g => g.id)), left = new Set(unsure.map(g => g.id))
      for (const id of ids) { left.delete(id); mine.delete(id); if (what === 'mine') mine.add(id); if (what === 'unsure') left.add(id) }
      games = all.filter(g => mine.has(g.id)); unsure = first.filter(g => left.has(g.id))
      return Promise.resolve(new Response(JSON.stringify({ games, unsure, asking: 0, ended: null }), { headers: { 'Content-Type': 'application/json' } })) } } void 0`)
  assert.match(await text('.whose-ask'), /有 3 場認不出是哪個帳號打的/)
  await click('.whose summary')
  assert.equal(await js(`document.querySelectorAll('.whose .wipe-row').length`), 3)
  for (const width of [1280, 460]) { await size(width, 820); assert.deepEqual(await squeezed(), [], `${width} 寬`) }
  await click('.whose .wipe-row:first-child .textlink:last-child')
  await until(`document.querySelectorAll('.whose .wipe-row').length === 2`, '不是')
  await click('.whose-all .btn')
  await until(`!document.querySelector('.whose').checkVisibility()`, '都答完')
  await click('.undo .btn')
  await until(`document.querySelector('.whose').checkVisibility()`, '還原')
  assert.deepEqual(await js('asked'), [['other', [a.id]], ['mine', [b.id, c.id]], ['unsure', [b.id, c.id]]])
  assert.deepEqual(errors, [])
})
