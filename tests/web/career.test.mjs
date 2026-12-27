// 生涯、成就、英雄分析：戰績旁邊的三頁。場次和大家的平均都是編的，這裡看數字對不對得上、按了去哪裡、缺資料時會不會壞。
import { test, beforeEach } from 'node:test'
import assert from 'node:assert/strict'
import { read, view, errors, js, until, wait, open, click, type, press, tell, size, hint, fits, squeezed } from './edge.mjs'
import { STATES, ready } from './states.mjs'
import { fixRoles } from '../../web/js/core/roles.js'

const FULL = await read('ui/games.json'), NORMS = await read('ui/norms.json')
const champions = fixRoles(await read('aramkit/res-champions.json')), roles = await read('aramkit/res-roles.json')
const q = JSON.stringify, num = v => Math.round(v).toLocaleString('en-US')
const texts = selector => js(`[...document.querySelectorAll(${q(selector)})].filter(e => e.checkVisibility()).map(e => e.innerText.replace(/\\s+/g, ' ').trim())`)
const text = async selector => (await texts(selector))[0] ?? null
const at = (path, what) => until(`location.hash === '#${path}' && document.querySelector('#outlet > .page')?.isConnected`, what ?? `到 ${path}`)
const played = FULL.games.filter(g => g.result === 'win' || g.result === 'loss'), told = played.filter(g => g.score), full = told.filter(g => g.score.teamDamage)
const won = list => list.filter(g => g.result === 'win').length, result = list => `${won(list)} 勝 ${list.length - won(list)} 敗`
const sum = (list, f) => list.reduce((n, g) => n + f(g.score), 0), kda = list => ((sum(list, s => s.kills) + sum(list, s => s.assists)) / Math.max(1, sum(list, s => s.deaths))).toFixed(2)
const of = id => played.filter(g => g.champion === id), used = [...new Set(played.map(g => g.champion))].sort((a, b) => of(b).length - of(a).length || won(of(b)) - won(of(a)))
const WORDS = ['夯', '頂級', '人上人', 'NPC', '拉完了']
const seen = id => until(`(() => { const r = document.querySelector('#game-${id}')?.getBoundingClientRect(); return r && r.top > 0 && r.bottom < innerHeight })()`, '捲到那一場')
/** 每一位英雄那張表：名字、幾場、KDA、評級、六格 */
const rows = () => js(`[...document.querySelectorAll('.heats .rt-row')].map(r => [...r.children].map(c => c.innerText.trim()))`)

beforeEach(async () => { ready(); view.give.live = STATES.待機.state; view.give.games = { games: FULL.games, ended: null }; await size(1262, 890) })

test('三個大標題換來換去：亮的是現在這一頁，下面的標題停在同一個高度；三頁是平的，返回一次就離開', async () => {
  await open('#/live', '.live')
  await click('#nav a[href="#/games"]')
  await until(`!!document.querySelector('.games .game')`, '戰績')
  const place = () => js(`[...document.querySelectorAll('.kin-tab')].map(e => Math.round(e.getBoundingClientRect().left) + ',' + Math.round(e.getBoundingClientRect().top))`)
  const tabs = await place(), top = selector => js(`Math.round(document.querySelector(${q(selector)}).getBoundingClientRect().top)`), below = await top('.favs-block h2')
  for (const [name, path, inside] of [['生涯', '/career', '.heats .rt-row'], ['成就', '/feats', '.trophy'], ['戰績', '/games', '.game'], ['成就', '/feats', '.trophy'], ['生涯', '/career', '.heats .rt-row']]) {
    await js(`[...document.querySelectorAll('.kin-tab')].find(e => e.textContent === '${name}').click()`)
    await until(`location.hash === '#${path}' && !!document.querySelector(${q(inside)})`, name)
    assert.deepEqual([await texts('.kin-tab'), await texts('.kin-tab[aria-current]'), await texts('.page h1')], [['戰績', '生涯', '成就'], [name], [name]])
    assert.deepEqual(await place(), tabs, `${name}：標題的位置沒有動`)
    assert.equal(await js(`document.querySelector('#nav a[aria-current]').textContent`), '戰績', '左邊選單還是在戰績')
  }
  assert.ok(Math.abs(await top('.heats h2') - below) <= 2, '「每一位英雄」和「常玩的英雄」一樣高')
  await js('history.back()')
  await at('/live', '一次就回到對局')
})

test('生涯：每種職業、平均、每一位英雄都和場次對得上；評級照設定的叫法', async () => {
  await open('#/career', '.heats .rt-row')
  assert.deepEqual([await text('.ring .won-part'), await text('.ring-say > .num')], [`${Math.round(won(played) / played.length * 100)} %`, result(played)])
  const kinds = Object.keys(roles).map(role => [role, played.filter(g => champions[g.champion].roles[0] === role)]).sort((a, b) => b[1].length - a[1].length)
  const said = await js(`[...document.querySelectorAll('.kin-row')].map(r => [...r.children].slice(2).map(c => c.textContent))`)
  assert.equal(said.length, 6)
  assert.deepEqual(said.map(r => r.slice(1, 3)), kinds.map(([, list]) => [`${Math.round(list.length / played.length * 100)}%`, list.length ? result(list) : '沒玩過']))
  for (const [i, [name, , , mark]] of said.entries()) {
    const role = Object.keys(roles).find(r => roles[r].name === name), list = kinds.find(k => k[0] === role)[1]
    assert.equal(kinds[i][1].length, list.length, `${name}：玩最多的在前面`)
    assert.equal(WORDS.includes(mark), list.some(g => g.score), `${name} 的評級`)
  }
  assert.equal(await js(`document.querySelectorAll('.ring circle:not(.ring-room)').length`), kinds.filter(k => k[1].length).length, '一種一段')
  const mean = f => (sum(full, f) / full.length).toFixed(1), part = (a, b) => `${Math.round(sum(full, a) / sum(full, b) * 100)}%`
  assert.deepEqual(await js(`[...document.querySelectorAll('.mean')].map(m => [m.children[0].textContent, m.children[1].textContent])`), [['KDA', kda(told)], ['擊殺', mean(s => s.kills)], ['陣亡', mean(s => s.deaths)], ['助攻', mean(s => s.assists)],
    ['傷害占整隊', part(s => s.damage, s => s.teamDamage)], ['參團', part(s => s.kills + s.assists, s => s.teamKills)]])
  const list = await rows()
  assert.deepEqual(list.map(r => r.slice(0, 3)), used.map(id => [champions[id].name, String(of(id).length), kda(of(id).filter(g => g.score))]))
  for (const [name, , , mark, ...cells] of list) {
    assert.ok(WORDS.includes(mark), `${name} 的評級`)
    assert.ok(cells.length === 6 && cells.every(c => /^\d+$/.test(c) && c >= 1 && c <= 99), `${name}：${cells}`)
  }
  assert.match(await hint('.heats .rt-row .heat'), /^傷害占整隊\s+你 \d+%，大家 \d+%\s+贏過 \d+%$/)
  await open('#/career', '.heats .rt-row', { tierNames: 'letters' })
  assert.ok((await rows()).every(r => /^[SABCD]$/.test(r[3])), '改叫 S、A、B')
})

test('生涯：按一種職業只看那一種，再按一次放開；按表頭照那一項排，再按反過來', async () => {
  await open('#/career', '.heats .rt-row')
  const first = await text('.kin-row > span'), role = Object.keys(roles).find(r => roles[r].name === first), names = async () => (await rows()).map(r => r[0])
  await click('.kin-row')
  assert.deepEqual(await names(), used.filter(id => champions[id].roles[0] === role).map(id => champions[id].name))
  assert.deepEqual(await js(`[document.querySelector('.kin-row').getAttribute('aria-pressed'), document.querySelectorAll('.ring .dim').length, document.querySelectorAll('.ring circle').length]`), ['true', new Set(played.map(g => champions[g.champion].roles[0])).size - 1, new Set(played.map(g => champions[g.champion].roles[0])).size + 1])
  await click('.kin-row')
  assert.equal((await names()).length, used.length)
  for (const [key, column] of [['kda', 2], ['dealt', 4], ['games', 1]]) {
    await click(`.rt-sort[data-key="${key}"]`)
    const down = (await rows()).map(r => +r[column])
    assert.deepEqual([down, await js(`document.querySelector('.rt-sort[data-key="${key}"]').getAttribute('aria-sort')`)], [down.toSorted((a, b) => b - a), 'descending'], key)
    await click(`.rt-sort[data-key="${key}"]`)
    const up = (await rows()).map(r => +r[column])
    assert.deepEqual(up, up.toSorted((a, b) => a - b), `${key} 反過來`)
  }
})

test('大家的平均一位一位才到：先看得到自己的數字，到一位補一位，列不會跳來跳去', async () => {
  view.give.norms = { champions: {}, busy: true }
  await open('#/career', '.heats .rt-row')
  const before = (await rows()).map(r => r[0])
  assert.ok((await rows()).every(r => r[2] && r.slice(3).every(c => c === '')), '還沒有的先空著')
  assert.equal(await js(`document.querySelectorAll('.career .tier').length`), 0)
  view.give.norms = { champions: { 157: NORMS.champions[157] }, busy: true }
  await tell('norms')
  await until(`document.querySelectorAll('.heats .tier').length === 1`, '到了一位')
  assert.deepEqual((await rows()).filter(r => r[4]).map(r => r[0]), [champions[157].name])
  view.give.norms = NORMS
  await tell('norms')
  await until(`document.querySelectorAll('.heats .tier').length === ${used.length}`, '全部到了')
  assert.deepEqual((await rows()).map(r => r[0]), before)
  assert.deepEqual(errors, [])
})

test('按英雄看他的分析：從生涯、從戰績都行，返回回到原本那一頁；大視窗按海克斯還是篩選', async () => {
  const [first] = used, name = champions[first].name
  await open('#/career', '.heats .rt-row')
  await click('.heats .rt-row')
  await at(`/mine/${first}`)
  await until(`document.querySelector('.poster h1')?.textContent === ${q(name)}`, name)
  assert.equal(await text('.back'), '返回生涯')
  await click('.back')
  await at('/career')

  await open('#/games', '.fav')
  const favorite = await text('.fav-name')
  await click('.fav')
  await until(`document.querySelector('.poster h1')?.textContent === ${q(favorite)}`, favorite)
  assert.equal(await text('.back'), '返回戰績')
  await press('Escape', 27)
  await until(`location.hash === '#/games' && !!document.querySelector('.fav')`, '回到戰績')
  assert.equal(await js(`document.querySelector('.games-bar input[type="search"], .games-bar .field input').value`), '', '沒有替他篩選')
  assert.equal(await text('.favs-block:first-child .more'), `全部 ${used.length} 位`)
  await click('.favs-block:nth-child(2) .fav')
  assert.equal(await js('location.hash'), '#/games')
  assert.equal(await js(`document.querySelector('.games-bar .field input').value`), await text('.favs-block:nth-child(2) .fav[aria-pressed="true"] .fav-name'))
  await click('.favs-block:first-child .more')
  await at('/career', '「全部」就是生涯')
})

test('看完一位英雄再返回、換分頁再換回來：排序和篩選都還在；從選單重新進去就是原本的樣子', async () => {
  const sorted = () => js(`(() => { const n = document.querySelector('.rt-sort[aria-sort$="ending"]'); return [n.dataset.key, n.getAttribute('aria-sort'), document.querySelector('.kin-row[aria-pressed="true"] > span')?.textContent ?? null] })()`)
  const names = async () => (await rows()).map(r => r[0]), poster = () => until(`!!document.querySelector('.poster h1')`, '英雄分析')
  await open('#/career', '.heats .rt-row')
  await click('.rt-sort[data-key="kda"]')
  await click('.kin-row')
  const then = [await sorted(), await names()]
  assert.deepEqual(then[0], ['kda', 'descending', await text('.kin-row > span')])
  await click('.heats .rt-row')
  await poster()
  await click('.back')
  await until(`!!document.querySelector('.heats .rt-row')`, '返回生涯')
  assert.deepEqual([await sorted(), await names()], then, '返回')
  await click('.kin-tab[href="#/feats"]')
  await until(`!!document.querySelector('.trophy')`, '成就')
  await click('.kin-tab[href="#/career"]')
  await until(`!!document.querySelector('.heats .rt-row')`, '再回生涯')
  assert.deepEqual([await sorted(), await names()], then, '換分頁再換回來')

  const list = () => js(`[document.querySelector('.games-bar input:checked').value, document.querySelector('.games-bar .field input').value, ...[...document.querySelectorAll('.games-list .game')].map(e => e.id)]`), hero = champions[used[0]].name
  await open('#/games', '.games .game')
  const whole = await list()
  await click('.games-bar .seg label:nth-of-type(2)')
  await type('.games-bar .field input', hero)
  await until(`document.querySelector('.games-met').textContent !== ''`, '篩好')
  const some = await list()
  assert.deepEqual(some.slice(0, 2), ['win', hero])
  assert.ok(some.length > 2 && some.length < whole.length, '有篩到幾場')
  await click('.favs-block:first-child .fav')
  await poster()
  await click('.back')
  await until(`!!document.querySelector('.games .game')`, '返回戰績')
  assert.deepEqual(await list(), some, '返回後還是篩好的')
  for (const [path, seen] of [['/career', '.heats'], ['/games', '.games .game']]) { await click(`.kin-tab[href="#${path}"]`); await until(`!!document.querySelector('${seen}')`, path) }
  assert.deepEqual(await list(), some, '換分頁再換回來')
  for (const [path, seen] of [['/live', '.live'], ['/games', '.games .game']]) { await click(`#nav a[href="#${path}"]`); await until(`!!document.querySelector('${seen}')`, path) }
  assert.deepEqual(await list(), whole, '從選單進去是全部')
  assert.deepEqual(errors, [])
})

test('英雄分析：數字和場次對得上；一場一張、顏色是輸贏；按一張到那一場，返回再回來', async () => {
  const id = 157, list = of(id), scored = list.filter(g => g.score), mean = key => (sum(scored, s => s[key]) / scored.length).toFixed(1)
  await open(`#/mine/${id}`, '.play-card')
  assert.deepEqual(await js(`[...document.querySelectorAll('.poster .fact')].map(f => f.children[1].textContent)`), [result(list), kda(scored), ['kills', 'deaths', 'assists'].map(mean).join('/'), `${(sum(scored, s => s.damage) / scored.length / 1e4).toFixed(1)} 萬`])
  assert.match(await text('.poster-say p'), new RegExp(`^${roles[champions[id].roles[0]].name}，和 116 萬場比$`))
  const [mark, ...rest] = (await text('.poster-mark')).split(' ')
  assert.ok(WORDS.includes(mark))
  assert.match(rest.join(' '), /^贏過 \d+%$/)
  assert.match(await js(`document.querySelector('.radar').getAttribute('aria-label')`), /^傷害贏過 \d+%(，..贏過 \d+%){5}$/)
  assert.deepEqual(await js(`[...document.querySelectorAll('.play-card')].map(c => [c.dataset.result, c.querySelector('b').textContent, !!c.querySelector('.tier')])`), list.map(g => [g.result, g.score ? [g.score.kills, g.score.deaths, g.score.assists].join('/') : { win: '勝利', loss: '失敗' }[g.result], !!g.score]))
  const last = list.at(-1)
  await js(`[...document.querySelectorAll('.play-card')].at(-1).click()`)
  await until(`location.hash === '#/games'`, '戰績')
  await seen(last.id)
  await js('history.back()')
  await until(`location.hash === '#/mine/${id}' && !!document.querySelector('.play-card')`, '回到英雄分析')
})

test('英雄分析：還沒拿到大家的平均時照樣看得到自己的數字，到了就補上；沒玩過的會說', async () => {
  view.give.norms = view.give['norms/157'] = { champions: {}, busy: true }
  await open('#/mine/157', '.play-card')
  assert.deepEqual([await text('.poster-mark'), await js(`document.querySelectorAll('.poster .tier, .radar-over').length`), (await texts('.poster .fact')).length], ['', 0, 4])
  assert.match(await text('.poster-say p'), /還沒拿到大家的數據$/)
  view.give['norms/157'] = NORMS
  await tell('norms')
  await until(`!!document.querySelector('.poster-mark .tier') && !!document.querySelector('.radar-over')`, '補上評級和雷達圖')
  assert.equal(await js(`document.querySelectorAll('.play-card .tier').length`), of(157).filter(g => g.score).length)
  await open('#/mine/1', '.poster')
  assert.equal(await text('.games-none'), '還沒有這位英雄的場次。')
  assert.deepEqual(errors, [])
})

test('成就：數字和階級都和場次對得上；按了到那一場，加起來的到生涯', async () => {
  await open('#/feats', '.trophy')
  const got = Object.fromEntries(await js(`[...document.querySelectorAll('.trophy')].map(t => { const [name, value] = [...t.querySelector('.trophy-say').children].map(e => e.textContent); return [name, [value, ['prismatic', 'gold', 'silver', 'none'].find(c => t.classList.contains(c))]] })`))
  const top = f => full.reduce((a, g) => f(g.score) > f(a.score) ? g : a), most = f => f(top(f).score), level = (v, ...steps) => ['none', 'silver', 'gold', 'prismatic'][steps.filter(s => v >= s).length]
  let run = 0, streak = 0
  for (const g of played) { run = g.result === 'win' ? run + 1 : 0; streak = Math.max(streak, run) }
  const wan = v => v >= 1e4 ? `${+(v / 1e4).toFixed(1)} 萬` : num(v), check = (name, value, say, ...steps) => assert.deepEqual(got[name], [say, level(value, ...steps)], name)
  assert.equal(Object.keys(got).length, 16)
  check('單場傷害', most(s => s.damage), wan(most(s => s.damage)), 5e4, 1e5, 15e4)
  check('單場擊殺', most(s => s.kills), num(most(s => s.kills)), 15, 25, 40)
  check('連勝', streak, `${streak} 場`, 3, 5, 10)
  check('五殺', sum(told, s => s.pentas), `${sum(told, s => s.pentas)} 次`, 1, 5, 20)
  check('全場傷害最高', full.filter(g => g.score.best.includes('damage')).length, `${full.filter(g => g.score.best.includes('damage')).length} 次`, 5, 25, 100)
  check('用過的英雄', used.length, `${used.length} 位`, 25, 75, Object.keys(champions).length)
  check('總擊殺', sum(full, s => s.kills), num(sum(full, s => s.kills)), 500, 2000, 1e4)
  check('總場數', played.length, `${played.length} 場`, 50, 200, 1000)
  const press = name => js(`[...document.querySelectorAll('.trophy')].find(t => t.querySelector('.trophy-say > span').textContent === '${name}').click()`)
  await press('單場傷害')
  await until(`location.hash === '#/games'`, '戰績')
  await seen(top(s => s.damage).id)
  await js('history.back()')
  await until(`location.hash === '#/feats' && !!document.querySelector('.trophy')`, '回到成就')
  await press('用過的英雄')
  await at('/career')
})

test('小視窗只有原本的戰績：沒有入口，按英雄是篩選，搜尋找不到，網址直接打、從大視窗按上一頁回來都是戰績', async () => {
  await size(460, 860)
  await open('#/games', '.games .game')
  assert.deepEqual([await texts('.kin-tab'), await js(`document.querySelector('.kin-line').checkVisibility()`), (await texts('.record')).length], [['戰績'], false, 4])
  await click('.fav')
  assert.deepEqual([await js('location.hash'), await js(`document.querySelector('.games-bar .field input').value`)], ['#/games', await text('.fav[aria-pressed="true"] .fav-name')])
  await click('.favs-block:first-child .more')
  assert.deepEqual([await js('location.hash'), await js(`document.querySelectorAll('.favs-block:first-child .fav').length`)], ['#/games', used.length > 5 ? new Set(played.slice(0, 20).map(g => g.champion)).size : used.length], '在原地展開')
  await click('.find')
  await until(`!!document.querySelector('.finder[open]')`, '搜尋')
  for (const word of ['生涯', '成就']) {
    await js(`{ const i = document.querySelector('#q'); i.value = ${q(word)}; i.dispatchEvent(new Event('input', { bubbles: true })) }`)
    assert.equal(await js(`[...document.querySelectorAll('.find-row > span')].some(e => e.textContent === ${q(word)})`), false, word)
  }
  for (const path of ['#/career', '#/feats', '#/mine/157']) { await open(path, '.page'); assert.equal(await js(`!!document.querySelector('.games .game')`), true, path) }
  // 介面放大到裝不下時換成戰績，縮回來就回到原本那一頁
  await size(1262, 890)
  await until(`!!document.querySelector('.poster')`, '變大就是英雄分析')
  await size(840, 600)
  await until(`!!document.querySelector('.games .game')`, '裝不下就是戰績')
})

test('從搜尋進去：直接到，返回不是搜尋', async () => {
  for (const [word, name, path] of [['生涯', '生涯', '/career'], ['英雄分析', '生涯', '/career'], ['五殺', '成就', '/feats'], ['獎盃', '成就', '/feats']]) {
    await open('#/champions', '.rt-row')
    await click('.find')
    await until(`!!document.querySelector('.finder[open]')`, '搜尋')
    await type('#q', word)
    await until(`[...document.querySelectorAll('.find-row > span')].some(e => e.textContent === '${name}')`, `${word} 找得到${name}`)
    await js(`[...document.querySelectorAll('.find-row')].find(e => e.children[1].textContent === '${name}').click()`)
    await until(`location.hash === '#${path}' && !!document.querySelector('.kin')`, name)
    assert.deepEqual(await js(`[document.querySelector('.finder').open, history.state.from ?? null]`), [false, null])
    await js('history.back()')
    await until(`!!document.querySelector('.rt-row') && location.hash === '#/champions'`, '回到原本那一頁')
  }
})

test('開著的時候打完一場：三頁都自己換成新的；沒有變就不動', async () => {
  view.give.games = { games: FULL.games.slice(1), ended: null }
  const count = { '#/career': `document.querySelector('.ring-say > .num').textContent`, '#/feats': `[...document.querySelectorAll('.trophy-say')].find(t => t.firstChild.textContent === '總場數').lastChild.textContent`, [`#/mine/${FULL.games[0].champion}`]: `document.querySelectorAll('.play-card').length` }
  for (const [path, say] of Object.entries(count)) {
    view.give.games = { games: FULL.games.slice(1), ended: null }
    await open(path, '.page')
    const was = await js(say), page = `document.querySelector('#outlet > .page')`
    await js(`${page}.dataset.old = 1`)
    await tell('games')
    await wait(150)
    assert.equal(await js(`${page}.dataset.old`), '1', `${path}：沒有變就不動`)
    view.give.games = { games: FULL.games, ended: null }
    await tell('games')
    await until(`!${page}.dataset.old && (${say}) !== ${q(was)}`, `${path} 換成新的`)
  }
})

test('一場都沒打過、只打過一場、沒讀到兩隊的，三頁都不會壞', async () => {
  const [first] = FULL.games, bare = { ...first, score: { ...first.score, teamDamage: null, teamKills: null, best: [] } }
  for (const [games, what] of [[[], '沒打過'], [[first], '一場'], [[{ ...first, score: null }], '沒讀到成績'], [[bare], '沒讀到兩隊'], [[{ ...first, result: 'remake' }], '只有重開的']]) {
    view.give.games = { games, ended: null }
    for (const path of ['#/career', '#/feats', `#/mine/${first.champion}`]) {
      await open(path, '.page')
      assert.doesNotMatch(await js(`document.querySelector('.page').innerText`), /null|undefined|NaN|Infinity|資料沒有載入/, `${what}：${path}`)
    }
    assert.deepEqual(errors, [], what)
  }
  view.give.games = { games: [], ended: null }
  await open('#/career', '.page')
  assert.deepEqual([await text('.games-none'), await js(`document.querySelectorAll('.ring, .heats').length`)], ['打完一場，就會算在這裡。', 0])
})

test('和大家比的算法：打得跟大家一樣就在中間；每種職業看重的不一樣；打得久不吃虧也不占便宜；兩隊沒讀到就不算', async () => {
  const got = await js(`import(location.origin + '/js/ui/stand.js').then(({ stand, gradeOf, AXES }) => {
    const norm = ${q(NORMS.champions[157])}, minutes = norm.length / 60
    const same = { damage: norm.share * 1e5, teamDamage: 1e5, kills: norm.join * 25, assists: norm.join * 25, teamKills: 50, deaths: norm.deaths, taken: norm.taken, held: norm.held, towers: norm.towers }
    const many = (more = {}, long = 1, role = 'Fighter') => { const s = Object.fromEntries(Object.entries(same).map(([k, v]) => [k, v * long])); return stand(Array.from({ length: 12 }, (_, id) => ({ id, length: norm.length * long, score: { ...s, ...Object.fromEntries(Object.entries(more).map(([k, f]) => [k, s[k] * f])) } })), norm, role) }
    const place = s => s.place, axis = (s, key) => s.axes.find(a => a.key === key)
    return {
      same: Object.fromEntries(['Tank', 'Fighter', 'Assassin', 'Mage', 'Marksman', 'Support'].map(r => [r, place(many({}, 1, r))])),
      weights: ['Tank', 'Fighter', 'Assassin', 'Mage', 'Marksman', 'Support'].map(r => { const w = many({}, 1, r).axes.map(a => a.weight); return [w.length, +w.reduce((a, b) => a + b, 0).toFixed(6), w.filter(Boolean).length === w.findLastIndex(Boolean) + 1] }),
      harder: [place(many({ damage: 1.6 })), axis(many({ damage: 1.6 }), 'dealt').place], dying: [place(many({ deaths: 1.6 })), axis(many({ deaths: 1.6 }), 'alive').place],
      tank: [place(many({ damage: 1.6 }, 1, 'Tank')), place(many({ taken: 1.6 }, 1, 'Tank'))], long: place(many({}, 1.35)),
      none: [stand([{ id: 1, length: 900, score: null }], norm, 'Mage'), stand([{ id: 1, length: 900, score: { ...same, teamDamage: null } }], norm, 'Mage'), stand([{ id: 1, length: 900, score: same }], undefined, 'Mage')],
      grades: [.95, .9, .8, .7, .5, .45, .3, .2, .1].map(gradeOf).join(''), all: Object.keys(AXES).length,
    } })`)
  for (const [role, place] of Object.entries(got.same)) assert.ok(place > .38 && place < .64, `${role} 跟大家一樣：${place}`)
  for (const [i, [axes, whole, front]] of got.weights.entries()) assert.deepEqual([axes, whole, front], [got.all, 1, true], `第 ${i + 1} 種職業：六項都有、加起來是 1、看重的在前面`)
  const usual = got.same.Fighter
  assert.ok(got.harder[0] > usual + .1 && got.harder[1] > .85, `傷害多六成：${got.harder}`)
  assert.ok(got.dying[0] < usual - .05 && got.dying[1] < .1, `陣亡多六成：${got.dying}`)
  assert.ok(Math.abs(got.tank[0] - got.same.Tank) < 1e-9 && got.tank[1] > got.same.Tank + .1, `坦克不看傷害、看扛了多少：${got.tank}`)
  assert.ok(Math.abs(got.long - usual) < .15, `一樣的打法打久一點：${got.long}`)
  assert.deepEqual([got.none, got.grades], [[null, null, null], 'SSAABBCCD'])
})

test('每一種寬度都不會疊字、不會超出畫面；放到最大時表格分成左右兩半', async () => {
  await fits([['live', '#/career', '.page'], ['live', '#/feats', '.page'], ['live', '#/mine/157', '.page']])
  for (const [width, height, heads] of [[1262, 890, 1], [2194, 1186, 2]]) {
    await size(width, height)
    await open('#/career', '.heats .rt-row')
    assert.equal(await js(`[...document.querySelectorAll('.rt-head')].filter(e => e.checkVisibility()).length`), heads, `${width} 寬`)
    assert.deepEqual(await squeezed(), [])
  }
  // 英雄分析的大圖貼齊右邊，不可以多出去（裝飾的圖上面不檢查，所以在這裡量）
  for (const width of [1262, 1600, 2194]) {
    await size(width, 1000)
    await open('#/mine/157', '.radar')
    const [more, gap] = await js(`(() => { const o = document.querySelector('#outlet'), s = document.querySelector('.splash').getBoundingClientRect(); return [o.scrollWidth - o.clientWidth, Math.round(o.getBoundingClientRect().left + o.clientWidth - s.right)] })()`)
    assert.deepEqual([more, gap], [0, 0], `${width} 寬`)
  }
  assert.deepEqual(errors, [])
})
