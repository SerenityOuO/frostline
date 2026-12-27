// 影片頁：清單、收藏、刪除、播放、縮短；設定頁的「自動剪片」和搜尋裡的項目。影片是合成的，不是遊戲畫面
import { test } from 'node:test'
import assert from 'node:assert/strict'
import { view, saved, errors, js, until, open, click, type, press, wait, size, tell, sent, watch, point, spot, drag, flick, hold, pull, drop, fits, calm } from './edge.mjs'

const at = (ago, hour) => { const d = new Date(); d.setDate(d.getDate() - ago); d.setHours(hour, 5, 0, 0); return new Date(d - d.getTimezoneOffset() * 6e4).toISOString().slice(0, 19) }
const kill = (at, champion) => ({ at, champion })
const clip = (id, champion, name, label, streak, when, more) => ({ id, champion, name, label, streak, at: when, length: 12, star: false, kills: [kill(8, 'Garen')], wide: true, tall: true, version: 'a1', ...more })
const FOUR = clip('雷茲_四殺', 'Ryze', '雷茲', '四殺', 4, at(0, 20), { kills: [kill(3, 'Garen'), kill(6, 'Lux'), kill(6.2, 'Ashe'), kill(9, 'Jinx')] })
const TWO = clip('雷茲_雙殺', 'Ryze', '雷茲', '雙殺', 2, at(0, 19))
const FIVE = clip('飛斯_五殺', 'Fizz', '飛斯', '五殺', 5, at(1, 21), { star: true })
const NEW = clip('新英雄_單殺', 'Nobody', '新英雄', '單殺', 1, at(40, 21), { length: 11.4, kills: [kill(8, 'Nobody')] })
const list = (...clips) => ({ problem: null, folder: 'D:\\影片\\霜線剪片', clips })
const path = c => `#/videos/${encodeURIComponent(c.id)}`
const card = c => `.clip[data-id="${c.id}"]`
const NAMES = `[...document.querySelectorAll('.clip')].map(e => e.querySelector('.clip-text').textContent)`
const FILM = `document.querySelector('.screen-film')`
let look = {}   // 平常把動畫關掉測比較快；動效那幾項才打開
/** 開著動畫測的，測完關回去 */
const moving = (name, run) => test(name, async () => { look = { motion: 'on' }; try { await run() } finally { look = {} } })
const show = async (...clips) => { view.give.clips = list(...clips); await open('#/videos', clips.length ? '.clip' : '.no-clips', look); await watch() }
const watchFilm = async (c, more = {}) => { view.give.clips = { ...list(c), ...more }; await open(path(c), '.screen-film', look); await until(`${FILM}.readyState >= 2 && document.querySelector('.reel-film i')`, '影片載入'); await watch() }
const near = (got, want, by, why) => assert.ok(Math.abs(got - want) <= by, `${why}：應該接近 ${want}，結果是 ${got}`)

test('照日期分組，新的在前面；四殺以上放大；不寫檔案多大；不認得的英雄照主程式給的名字', async () => {
  await show(FOUR, TWO, FIVE, NEW)
  const d = new Date(NEW.at)
  assert.deepEqual(await js(`[...document.querySelectorAll('.day h2')].map(e => e.textContent)`), ['今天', '昨天', `${d.getMonth() + 1} 月 ${d.getDate()} 日`])
  assert.deepEqual(await js(NAMES), ['雷茲四殺', '雷茲雙殺', '飛斯五殺', '新英雄單殺'])
  assert.deepEqual(await js(`[...document.querySelectorAll('.clip')].map(e => [e.querySelector('.clip-len').textContent, e.matches('.grand'), e.querySelector('.star').ariaPressed])`), [['0:12', true, 'false'], ['0:12', false, 'false'], ['0:12', true, 'true'], ['0:11', false, 'false']])
  const [big, small] = await js(`[...document.querySelectorAll('.clip')].slice(0, 2).map(e => e.offsetWidth)`)
  assert.ok(big > small * 1.9, '四殺那張要大')
  assert.equal(await js(`/\\d\\s*[MG]B/i.test(document.querySelector('.page').innerText)`), false)
  assert.equal(await js(`document.querySelector('#nav [aria-current]').textContent`), '影片')
  assert.equal(await js(`document.querySelector('.videos .problem').hidden`), true)
})

test('主程式說影片變了：新的補進來，勾著的還勾著；有問題就寫出來', async () => {
  await show(TWO)
  await click(`${card(TWO)} .clip-tick`)
  view.give.clips = { ...list(FOUR, TWO), problem: '找不到 ffmpeg' }
  await tell('clips')
  await until(`document.querySelectorAll('.clip').length === 2`, '新的影片')
  assert.deepEqual(await js(NAMES), ['雷茲四殺', '雷茲雙殺'])
  assert.deepEqual(await js(`[...document.querySelectorAll('.clip.on')].map(e => e.dataset.id)`), [TWO.id])
  assert.equal(await js(`document.querySelector('.videos .problem').innerText`), '找不到 ffmpeg')
})

test('收藏：按了就記住，沒存成就變回來', async () => {
  await show(TWO)
  view.give['clips/star'] = {}
  await point(card(TWO))
  await click(`${card(TWO)} .star`)
  assert.deepEqual(await js('asked'), [['clips/star', { name: TWO.id, on: true }]])
  assert.equal(await js(`document.querySelector('.star').ariaPressed`), 'true')
  view.give['clips/star'] = null
  await click(`${card(TWO)} .star`)
  await wait(150)
  assert.equal(await js(`document.querySelector('.star').ariaPressed`), 'true', '沒存成')
})

test('勾很多支一起刪：勾了之後點影片是勾選，不是打開；刪不掉的會回來', async () => {
  await show(FOUR, TWO, FIVE)
  await point(card(FOUR))
  await click(`${card(FOUR)} .clip-tick`)
  await click(`${card(TWO)} .clip-open`)
  assert.equal(await js(`document.querySelector('.clip-picked strong').textContent`), '已選 2 支')
  assert.equal(await js('location.hash'), '#/videos')
  await press('Escape', 27)
  assert.equal(await js(`document.querySelectorAll('.clip.on').length`), 0)
  await until(`document.querySelector('.clip-picked').hidden`, '那條收下去')
  await click(`${card(FOUR)} .clip-tick`)
  await click(`${card(TWO)} .clip-open`)
  view.give['clips/delete'] = {}
  view.give.clips = list(TWO, FIVE)   // 雙殺那支正在播，刪不掉
  await click('.clip-picked .drop')
  await until(`document.querySelectorAll('.clip').length === 2`, '刪完')
  assert.deepEqual(await js('asked'), [['clips/delete', { names: [FOUR.id, TWO.id] }]])
  assert.deepEqual(await js(NAMES), ['雷茲雙殺', '飛斯五殺'])
  await until(`document.querySelector('.clip-picked').hidden && !document.querySelector('.gone')`, '化掉的有清掉')
})

test('還沒有影片：關著時可以直接打開', async () => {
  await show()
  const said = await js(`document.querySelector('.no-clips p').textContent`)
  await click('.no-clips .btn')
  await until(`!document.querySelector('.no-clips .btn')`, '按鈕收起來')
  assert.deepEqual(saved, [{ clips: true }])
  assert.notEqual(await js(`document.querySelector('.no-clips p').textContent`), said)
})

test('點開就播；擊殺照時間立在上面、不疊在一起，點了從前面一點點開始', async () => {
  await show(FOUR, TWO)
  await click(`${card(FOUR)} .clip-open`)
  await until(`${FILM} && !${FILM}.paused && ${FILM}.currentTime > .15`, '自己開始播')
  assert.equal(await js(`document.querySelector('.film-name').textContent`), '雷茲四殺')
  assert.equal(await js(`document.querySelector('.back').textContent`), '返回影片')
  const film = await js(`(({ left, width }) => ({ left, width }))(document.querySelector('.reel-film').getBoundingClientRect())`)
  const lines = await js(`[...document.querySelectorAll('.kill i')].map(e => e.getBoundingClientRect().left)`)
  FOUR.kills.forEach((k, i) => near(lines[i], film.left + film.width * k.at / 12, 2, `第 ${i + 1} 個擊殺`))
  const faces = await js(`[...document.querySelectorAll('.kill img')].map(e => e.getBoundingClientRect().left)`)
  for (let i = 1; i < faces.length; i++) assert.ok(faces[i] - faces[i - 1] >= 34, `第 ${i} 和 ${i + 1} 個頭像疊在一起`)
  await click('.kill:nth-child(4)')
  await until(`${FILM}.currentTime > 7.45 && !${FILM}.paused`, '從第四個擊殺前面開始播')
  assert.ok(await js(`${FILM}.currentTime`) < 8.6)
  await click('.back')
  await until(`location.hash === '#/videos' && !!document.querySelector('.clip')`, '回到清單')
})

test('爆發：一瞬間打掉很多血的，沒有擊殺也有自己的一段；時間軸上是閃電，點了從前面一點點開始', async () => {
  const BURST = clip('雷茲_爆發', 'Ryze', '雷茲', '爆發', 0, at(0, 19), { kills: [], peak: 8, match: '2026-12-24_1900_雷茲' }), BOTH = clip('雷茲_三殺', 'Ryze', '雷茲', '三殺', 3, at(0, 20), { kills: [kill(8, 'Garen'), kill(9, 'Lux')], peak: 7.5, match: '2026-12-24_1900_雷茲' }), two = { ...TWO, match: '2026-12-24_1900_雷茲' }
  await show(two, BURST, BOTH, NEW)
  assert.deepEqual(await js(NAMES), ['雷茲三殺', '雷茲雙殺', '雷茲爆發', '新英雄單殺'], '同一場裡排在雙殺後面')
  assert.equal(await js(`document.querySelector('${card(BURST)} .streak').className`), 'streak tB')
  await click(`${card(BURST)} .clip-open`)
  await until(`${FILM} && document.querySelectorAll('.kill').length === 1`, '時間軸上有一個')
  assert.equal(await js(`document.querySelector('.kill').getAttribute('aria-label')`), '爆發，0:08')
  await click('.kill')
  await until(`${FILM}.currentTime > 6.4 && ${FILM}.currentTime < 8 && !${FILM}.paused`, '從那前面開始播')
  await watchFilm(BOTH)
  assert.deepEqual(await js(`[...document.querySelectorAll('.kill')].map(e => e.getAttribute('aria-label'))`), ['爆發，0:07', '擊殺蓋倫，0:08', '擊殺拉克絲，0:09'])
  view.give['clips/trim'] = { ...BOTH, length: 6, version: 'b2', kills: [kill(2, 'Garen'), kill(3, 'Lux')], peak: 1.5 }
  await drag(await spot('.grip.l'), await spot('.reel-film', .5))
  await click('.film-save .btn:not(.quiet)')
  await until(`document.querySelector('.kill').getAttribute('aria-label') === '爆發，0:01'`, '縮短之後跟著移')
  look = { motion: 'on' }
  try {
    await show(BURST)
    await point(card(BURST))
    await until(`document.querySelector('.clip-film')?.currentTime > 5`, '停在封面上，從爆發前面一點點開始播')
  } finally { look = {} }
})

moving('滑鼠停在封面上就直接播，移開就收掉；點下去同一支接著用，倒回最前面再播；看完縮回原本那一格', async () => {
  await show(FOUR, TWO)
  const small = `document.querySelector('${card(TWO)} .clip-film')`
  await point(card(TWO))
  await until(`${small} && !${small}.paused && document.querySelector('${card(TWO)}').matches('.live')`, '格子裡播起來')
  assert.ok(await js(`${small}.muted && ${small}.currentTime > 5.5`), '沒有聲音，從第一殺前面一點開始')
  await point(card(FOUR))
  await until(`!${small} && !!document.querySelector('${card(FOUR)}.live')`, '換一格，前一格收掉')
  await js(`{ window.same = document.querySelector('.clip-film'); const old = document.startViewTransition; window.named = []; document.startViewTransition = function (fn) { named.push(document.querySelector('.clip.live .clip-pic')?.style.viewTransitionName); return old.call(this, fn) } } void 0`)
  await click(`${card(FOUR)} .clip-open`)
  await until(`${FILM} === same && !same.paused && !same.muted && !same.loop && same.currentTime < 2`, '同一支，從頭播')
  assert.deepEqual(await js('named'), ['film'], '封面那一格長成影片')
  await until(`!document.querySelector('.reel-sweep').children.length`, '掃過去的那條線收掉')
  assert.deepEqual(await js(`[document.querySelectorAll('video').length, document.querySelectorAll('.reel-head b').length]`), [1, 1])
  await click('.back')
  await until(`location.hash === '#/videos' && !!document.querySelector('.clip')`, '回到清單')
  await until(`!('back' in document.documentElement.dataset) && ![...document.querySelectorAll('.clip-pic')].some(e => e.style.viewTransitionName)`, '縮回去之後有收乾淨')
})

moving('勾起來刪：原地化掉，還在的滑過去補上，最後沒有留下東西；新剪好的由白線帶出來', async () => {
  await show(FOUR, TWO, FIVE)
  await point(card(FOUR))
  await click(`${card(FOUR)} .clip-tick`)
  await until(`!document.querySelector('.clip-picked').hidden`, '那條浮上來')
  view.give['clips/delete'] = {}
  view.give.clips = list(TWO, FIVE)
  await click('.clip-picked .drop')
  await until(`!!document.querySelector('.gone')`, '化掉')
  await until(`!document.querySelector('.gone') && document.querySelector('.clip-picked').hidden && document.querySelectorAll('.clip').length === 2`, '收乾淨')
  view.give.clips = list(NEW, TWO, FIVE)
  await tell('clips')
  await until(`document.querySelectorAll('.clip').length === 3`, '新的進來')
  assert.ok(await js(`document.querySelector('${card(NEW)}').getAnimations({ subtree: true }).some(a => a.effect.pseudoElement === '::before')`), '白線帶出來')
  await until(`!document.getAnimations().some(a => a.playState === 'running' && !a.effect.target.closest('.undo'))`, '停下來')
})

moving('在播放頁按刪除：先縮回自己那一格，縮回去了才真的刪，從那一格化掉', async () => {
  await show(FOUR, TWO)
  await click(`${card(TWO)} .clip-open`)
  await until(`${FILM} && !${FILM}.paused && !document.querySelector('.reel-sweep').children.length`, '打開')
  view.give['clips/delete'] = { toJSON: () => (view.give.clips = list(FOUR), {}) }   // 刪了之後，清單才少那一支
  await js(`{ window.order = []; const old = document.startViewTransition
    document.startViewTransition = function (fn) { const t = old.call(this, fn); t.finished.then(() => order.push('縮回去', asked.length)); return t }
    new MutationObserver(() => { const x = document.querySelector('.clip.gone'); if (x && !order.includes(x.dataset.id)) order.push(x.dataset.id) }).observe(document.body, { subtree: true, childList: true }) } void 0`)
  await click('.film-acts .textlink:last-child')
  await until(`order.length === 3 && asked.length && !document.querySelector('.gone')`, '化掉')
  assert.deepEqual(await js('order'), ['縮回去', 0, TWO.id])
  assert.deepEqual(await js(`[asked[0], ${NAMES}]`), [['clips/delete', { names: [TWO.id] }], ['雷茲四殺']])
})

moving('橫式、直式一直切也不會留下東西；播到擊殺時頭像亮起來，倒回去就暗掉', async () => {
  await watchFilm(TWO)
  const pick = n => click(`.film-bar .seg label:nth-of-type(${n})`)
  for (const n of [2, 1, 2, 1, 2]) { await pick(n); await wait(90) }
  await until(`!document.querySelector('.screen-shot') && ${FILM}.src.includes('/tall?') && !${FILM}.getAnimations().length`, '換好了')
  const lit = `document.querySelector('.kill').matches('.past')`
  await js(`${FILM}.currentTime = 7.6`)
  await until(`!${FILM}.seeking`, '跳過去')
  if (await js(`${FILM}.paused`)) await click('.round')
  await until(lit, '播到擊殺')
  await until(`document.querySelector('.kill').getAnimations({ subtree: true }).some(a => a.effect.pseudoElement === '::after')`, '一圈光')
  await press('ArrowLeft', 37)
  await until(`!${lit}`, '倒回去')
  await press(' ', 32)
  await until(`${FILM}.paused && !document.getAnimations().some(a => a.playState === 'running')`, '停著的時候完全不動')
})

moving('全螢幕：叫視窗放大，影片鋪滿；手停下來播放列就收起來；按鈕、Esc、換頁都會縮回去', async () => {
  await watchFilm(FOUR)
  const BUTTON = '.film-bar > .plain-icon:last-child'
  const small = () => until(`!document.querySelector('.film').matches('.full') && !document.querySelector('.curtain')`, '縮回來')
  const told = async () => (await sent()).filter(m => m.type === 'full').map(m => m.data)
  const fills = `(r => r.x === 0 && r.y === 0 && r.width === innerWidth && r.height === innerHeight)(document.querySelector('.screen').getBoundingClientRect())`
  const tops = () => js(`['#nav a', '#nav a:last-of-type', '#titlebar a, #titlebar button', '#titlebar button:last-of-type'].map(s => { const r = document.querySelector(s).getBoundingClientRect(); return !!document.elementFromPoint(r.x + r.width / 2, r.y + r.height / 2).closest('.film') })`)
  await click(BUTTON)
  await until(`document.querySelector('.film').matches('.full') && !document.querySelector('.curtain') && !document.getAnimations().some(a => a.playState === 'running') && ${fills}`, '鋪滿')
  assert.deepEqual(await told(), [true])
  assert.deepEqual(await tops(), [true, true, true, true], '選單和標題列不可以疊在影片上')
  if (await js(`${FILM}.paused`)) await press(' ', 32)
  await until(`document.querySelector('.film').matches('.calm')`, '收起來')
  await point('.screen'); await until(`!document.querySelector('.film').matches('.calm')`, '動一下滑鼠又出現')
  await click(BUTTON); await small()
  assert.deepEqual(await tops(), [false, false, false, false], '縮回來選單就在了')
  assert.deepEqual(await told(), [true, false])
  await press('f', 70)
  await until(`document.querySelector('.film').matches('.full') && !document.querySelector('.curtain')`, '按 F')
  await press('Escape', 27); await small()
  await press('f', 70)
  await until(`document.querySelector('.film').matches('.full')`, '按 F 也可以')
  await js(`location.hash = '#/videos'`)
  await until(`!!document.querySelector('.clip') && !document.querySelector('.film')`, '換頁')
  assert.deepEqual(await told(), [true, false, true, false, true, false])
})

moving('系統關掉動畫：不自己播，也沒有任何東西在動，功能照常', async () => {
  await calm(true)
  try {
    await show(FOUR, TWO)
    await point(card(TWO)); await wait(260)
    assert.equal(await js(`document.querySelectorAll('.clip-film').length`), 0, '不自己播')
    await click(`${card(TWO)} .clip-open`)
    await until(`${FILM} && !${FILM}.paused && ${FILM}.currentTime < 2`, '照樣從頭播')
    await click('.film-bar .seg label:nth-of-type(2)'); await until(`${FILM}.videoHeight > ${FILM}.videoWidth`, '直接換')
    assert.equal(await js(`document.querySelectorAll('.screen-shot').length + document.getAnimations().filter(a => a.playState === 'running' && a.effect.getComputedTiming().duration > 1).length`), 0)
    view.give['clips/delete'] = {}; view.give.clips = list(FOUR)
    await click('.film-acts .textlink:last-child')
    await until(`location.hash === '#/videos' && document.querySelectorAll('.clip').length === 1`, '刪掉，回到清單')
  } finally { await calm(false) }
})

const NAME = `document.querySelector('.film-name').textContent`
/** 在播放頁按住畫面拖這麼遠，等它換成這一支、自己播起來 */
const swipe = async (far, want) => {
  const from = await spot('.screen')
  await drag(from, { x: from.x + far, y: from.y + 9 })
  await until(`${NAME} === '${want}' && ${FILM}.readyState >= 2 && !${FILM}.paused && !${FILM}.muted`, `換成${want}`)
}

test('按住畫面往左拖是下一支、往右拖是上一支，順序和清單一樣；返回是回清單，不是剛才那支', async () => {
  await show(FOUR, TWO, FIVE)
  await click(`${card(FOUR)} .clip-open`)
  await until(`${FILM}?.readyState >= 2 && !${FILM}.paused`, '打開')
  await swipe(-420, '雷茲雙殺')
  assert.equal(await js(`document.querySelectorAll('.kill').length`), 1, '下面的時間軸也要換')
  await swipe(-420, '飛斯五殺')
  assert.equal(await js(`document.querySelector('.star').ariaPressed`), 'true', '收藏也是這一支的')
  await swipe(420, '雷茲雙殺')
  assert.deepEqual(await js(`[document.querySelectorAll('video').length, decodeURIComponent(location.hash), document.querySelector('.back').textContent]`), [1, `#/videos/${TWO.id}`, '返回影片'])
  await click('.back')
  await until(`location.hash === '#/videos' && document.querySelectorAll('.clip').length === 3`, '回到清單')
})

test('拖一點點就放開會彈回來，也不算點一下；那一邊沒有了只拉得動一點點；輕輕一甩也會換', async () => {
  await show(FOUR, TWO)
  await click(`${card(FOUR)} .clip-open`)
  await until(`${FILM}?.readyState >= 2 && !${FILM}.paused`, '打開')
  const a = await spot('.screen'), home = `document.querySelectorAll('video').length === 1 && !${FILM}.style.transform && !${FILM}.getAnimations().length`
  await hold(a, { x: a.x - 70, y: a.y })
  assert.deepEqual(await js(`[document.querySelectorAll('.screen video').length, ${FILM}.style.transform]`), [2, 'translateX(-70px)'], '旁邊那支跟著露出來')
  await wait(120)   // 停住才放開，不是甩
  await drop({ x: a.x - 70, y: a.y })
  await until(home, '彈回來')
  assert.equal(await js(`${FILM}.paused`), false, '拖完放開不是點一下，不會變成暫停')
  await hold(a, { x: a.x + 300, y: a.y })
  assert.deepEqual(await js(`[document.querySelectorAll('.screen video').length, ${FILM}.style.transform]`), [1, 'translateX(75px)'], '前面沒有了')
  await drop({ x: a.x + 300, y: a.y })
  await until(home, '彈回來')
  assert.deepEqual(await js(`[${NAME}, ${FILM}.paused]`), ['雷茲四殺', false], '還是同一支，繼續播')
  await drag(a, { x: a.x - 20, y: a.y - 200 })
  assert.deepEqual(await js(`[${NAME}, document.querySelectorAll('.screen video').length]`), ['雷茲四殺', 1], '往上拖不算')
  await js(`${FILM}.paused && ${FILM}.play()`)
  await flick(a, { x: a.x - 90, y: a.y })
  await until(`${NAME} === '雷茲雙殺' && !${FILM}.paused`, '甩一下就換')
})

for (const [size1, wide, high] of [['小視窗', 460, 820], ['一般', 1280, 800], ['放到最大', 2194, 1234]]) test(`按住畫面往下拖就回清單：${size1}`, async () => {
  try {
    await size(wide, high)
    await show(FOUR, TWO)
    await click(`${card(FOUR)} .clip-open`)
    await until(`${FILM}?.readyState >= 2 && !${FILM}.paused`, '打開')
    const a = await spot('.screen'), room = await js(`document.querySelector('.screen').clientHeight`), look = `(s => [!!s.style.transform, s.matches('.sinking'), document.querySelector('.film-bar').style.opacity])(document.querySelector('.screen'))`
    const bars = `(o => o.scrollHeight - o.clientHeight)(document.querySelector('#outlet'))`, before = await js(bars)
    // 一點點：跟著手走、旁邊淡掉，放開彈回來，繼續播
    const near1 = { x: a.x + 6, y: a.y + Math.round(room * .12) }
    await hold(a, near1)
    const held = await js(look)
    assert.ok(held[0] && held[1] && Number(held[2]) < 1, `跟著手走：${held}`)
    await wait(120); await drop(near1)
    await until(`(s => !s.style.transform && !s.matches('.sinking'))(document.querySelector('.screen'))`, '彈回來')
    assert.deepEqual(await js(`[${NAME}, ${FILM}.paused, document.querySelector('.film-bar').style.opacity]`), ['雷茲四殺', false, ''])
    // 夠遠：回清單
    const far = { x: a.x - 30, y: a.y + Math.round(room * .4) }
    await hold(a, far)
    assert.ok(await js(bars) <= before, '不會多出捲軸')
    await wait(120); await drop(far)
    await until(`location.hash === '#/videos' && document.querySelectorAll('.clip').length === 2 && !document.querySelector('.film')`, '回清單')
    // 輕輕往下一甩也算；換過一支再拖也是回清單
    await click(`${card(FOUR)} .clip-open`)
    await until(`${FILM}?.readyState >= 2 && !${FILM}.paused`, '再打開')
    await swipe(-Math.round(wide * .35), '雷茲雙殺')
    const b = await spot('.screen')
    await flick(b, { x: b.x + 9, y: b.y + 70 })
    await until(`location.hash === '#/videos' && !document.querySelector('.film')`, '甩一下就回清單')
  } finally { await size(1240) }
})

moving('全螢幕往下拖：先縮回視窗，再縮回自己那一格', async () => {
  await show(FOUR, TWO)
  await click(`${card(FOUR)} .clip-open`)
  await until(`${FILM}?.readyState >= 2 && !${FILM}.paused`, '打開')
  await wait(700)
  await press('f', 70)
  await until(`document.querySelector('.film').matches('.full') && !document.querySelector('.curtain')`, '全螢幕')
  const a = await spot('.screen'), to = { x: a.x, y: a.y + 330 }
  await hold(a, to); await wait(120); await drop(to)
  await until(`location.hash === '#/videos' && !document.querySelector('.film, .curtain') && document.querySelectorAll('.clip').length === 2`, '回清單')
  assert.equal((await sent()).filter(m => m.type === 'full').at(-1).data, false, '視窗縮回來了')
})

test('點影片的英雄到戰績那一場，返回是回影片；戰績裡沒有的、合輯只是名字', async () => {
  const begun = Date.parse(FOUR.at) - 12 * 6e4
  const game = (id, at, champion) => ({ id, at, length: 1200, champion, style: null, augments: [], items: [], result: 'win', score: null })
  view.give.games = { games: [game(9001, begun, 13), game(9002, begun - 36e5 * 5, 13), game(9003, begun + 6e4, 22)], ended: 0, unsure: [], asking: 0 }
  try {
    await show(FOUR, FIVE)
    assert.deepEqual(await js(`[...document.querySelectorAll('.clip-game-name')].map(e => [e.tagName, e.textContent.slice(0, 2)])`), [['BUTTON', '雷茲'], ['HEADER', '飛斯']])
    // 戰績頁一到就把「要看哪一場」用掉，所以在送出去的時候記下來
    await js(`{ window.went = []; const push = history.pushState.bind(history); history.pushState = (s, ...more) => { if (s.focus) went.push(s.focus); return push(s, ...more) } } void 0`)
    await click('.clip-game-name.to-game')
    await until(`location.hash === '#/games' && String(went) === '9001'`, '到戰績那一場')
    await js('history.back()')
    await until(`location.hash === '#/videos' && !!document.querySelector('.to-game')`, '回影片')
    await click(`${card(FOUR)} .clip-open`)
    await until(`!!document.querySelector('.film-name .to-game')`, '播放頁')
    await click('.film-name .to-game')
    await until(`location.hash === '#/games' && String(went) === '9001,9001'`, '播放頁也到得了')
    await js('history.back()')
    await until(`decodeURIComponent(location.hash) === '#/videos/${FOUR.id}' && !!document.querySelector('.film')`, '回到剛才那支')
  } finally { delete view.give.games }
})

test('正在看直式、全螢幕的，拖過去還是直式、全螢幕；那支沒有直式就看橫式', async () => {
  const LAST = clip('雷茲_三殺', 'Ryze', '雷茲', '三殺', 3, at(0, 18), { tall: false })
  await show(FOUR, TWO, LAST)
  await click(`${card(FOUR)} .clip-open`)
  await until(`${FILM}?.readyState >= 2`, '打開')
  await click('.film-bar .seg label:last-of-type')
  await until(`document.querySelector('.screen').matches('.tall') && ${FILM}.src.includes('/tall?') && ${FILM}.readyState >= 2`, '直式')
  await press('f', 70)
  await until(`document.querySelector('.film').matches('.full') && !document.querySelector('.curtain')`, '全螢幕')
  // 直式兩邊空很多，旁邊那支還是要貼著走，不用拖很遠才看得到
  const b = await spot('.screen')
  await hold(b, { x: b.x - 60, y: b.y })
  const beside = await js(`(() => { const [a, b] = [...document.querySelectorAll('.screen video')].map(v => v.getBoundingClientRect()), s = document.querySelector('.screen'); return { gap: b.x - a.x - s.clientHeight * 9 / 16, room: s.clientWidth - s.clientHeight * 9 / 16, clear: getComputedStyle(document.querySelector('.screen-shot')).opacity } })()`)
  assert.ok(beside.room > 200, '測的時候兩邊要真的有空')
  near(beside.gap, 28, 1, '兩支中間')
  assert.equal(beside.clear, '1')
  await wait(120); await drop({ x: b.x - 60, y: b.y })
  await until(`document.querySelectorAll('video').length === 1 && !${FILM}.style.transform && !${FILM}.getAnimations().length`, '彈回來')
  const told = async () => (await sent()).filter(m => JSON.stringify(m).includes('full')).length, before = await told()
  await swipe(-420, '雷茲雙殺')
  assert.deepEqual(await js(`[document.querySelector('.screen').matches('.tall'), ${FILM}.src.includes('/tall?'), document.querySelector('.film').matches('.full'), document.querySelector('.film-bar .seg input:checked').value]`), [true, true, true, 'tall'])
  assert.equal(await told(), before, '視窗不用縮回來再放大')
  await swipe(-420, '雷茲三殺')
  assert.deepEqual(await js(`[document.querySelector('.screen').matches('.tall'), ${FILM}.src.includes('/wide?'), document.querySelector('.film').matches('.full')]`), [false, true, true])
  await press('Escape', 27)
  await until(`!document.querySelector('.film').matches('.full') && !document.querySelector('.curtain')`, '離開全螢幕')
  assert.equal(await told(), before + 1)
})

moving('開著動畫：兩支排在一起滑過去，換好之後不重開檔案；一路拖到很後面，返回時清單捲到那一格', async () => {
  const many = Array.from({ length: 9 }, (_, i) => clip(`第${i}支`, 'Ryze', `第${i}支`, '雙殺', 2, at(0, 20 - i)))
  await size(1240, 620)
  await show(...many)
  await click(`${card(many[0])} .clip-open`)
  await until(`${FILM}?.readyState >= 2 && !${FILM}.paused`, '打開')
  await wait(700)
  const a = await spot('.screen')
  await hold(a, { x: a.x - 300, y: a.y })
  await until(`document.querySelector('.screen-shot')?.readyState >= 2`, '旁邊那支開好了')
  await js(`window.beside = document.querySelector('.screen-shot'); void 0`)
  await drop({ x: a.x - 300, y: a.y })
  await until(`location.hash.includes(encodeURIComponent('第1支')) && !document.querySelector('.screen-shot')`, '換過去')
  assert.ok(await js(`${FILM} === window.beside && !${FILM}.style.transform && ${FILM}.getAnimations().length === 0`), '就是剛剛那支，擺在正中間')
  for (let i = 2; i < 9; i++) {
    const b = await spot('.screen')
    await flick(b, { x: b.x - 120, y: b.y })
    await until(`location.hash.includes(encodeURIComponent('第${i}支')) && document.querySelector('.reel-film') && ${FILM}.readyState >= 2 && !document.querySelector('.screen-shot')`, `第 ${i} 支`)
  }
  await click('.back')
  await until(`location.hash === '#/videos' && !!document.querySelector('${card(many[8])}')`, '回到清單')
  const r = await js(`(({ top, bottom }) => ({ top, bottom, high: innerHeight }))(document.querySelector('${card(many[8])}').getBoundingClientRect())`)
  assert.ok(r.top > 40 && r.bottom < r.high + 1, `最後看的那一格要在畫面裡：${JSON.stringify(r)}`)
})

moving('打開的動畫還沒播完、上一支還在滑過去就又拖：一樣算，不用等它停', async () => {
  const many = Array.from({ length: 5 }, (_, i) => clip(`第${i}支`, 'Ryze', `第${i}支`, '雙殺', 2, at(0, 20 - i)))
  await show(...many)
  await click(`${card(many[0])} .clip-open`)
  await until(`!!document.querySelector('.reel-film')`, '換到播放頁')
  const a = await spot('.screen')
  assert.ok(await js(`document.getAnimations().some(x => x.effect.pseudoElement?.startsWith('::view-transition'))`), '還在長大的時候就要按下去')
  await drag(a, { x: a.x - 420, y: a.y })
  await until(`location.hash.includes(encodeURIComponent('第1支'))`, '第一下就算')
  await until(`document.querySelector('.back')`, '還在滑')
  for (let i = 0; i < 3; i++) await drag(a, { x: a.x - 420, y: a.y })   // 一下接一下，中間都不等
  await until(`location.hash.includes(encodeURIComponent('第4支')) && !document.querySelector('.screen-shot') && !${FILM}.paused`, '每一下都換一支')
  assert.equal(await js(`document.querySelectorAll('video').length`), 1)
})

test('靜音之後拖過去還是靜音；下一支打不開會說', async () => {
  await show(FOUR, TWO, FIVE)
  await click(`${card(FOUR)} .clip-open`)
  await until(`${FILM}?.readyState >= 2 && !${FILM}.paused`, '打開')
  await press('m', 77)
  const a = await spot('.screen')
  await drag(a, { x: a.x - 420, y: a.y })
  await until(`${NAME} === '雷茲雙殺' && !${FILM}.paused`, '下一支')
  assert.deepEqual(await js(`[${FILM}.muted, document.querySelector('.sound button').ariaPressed]`), [true, 'true'])
  view.pictures = false
  try {
    await drag(a, { x: a.x - 420, y: a.y })
    await until(`${NAME} === '飛斯五殺' && document.querySelector('.film-wrong').textContent === '這支影片打不開'`, '說打不開')
  } finally { view.pictures = true }
})

test('點了影片，還沒打開就又去別的頁：那支影片不會躲在後面聽鍵盤', async () => {
  await show(FOUR, TWO)
  await js(`document.querySelector('.clip-open').click(); for (const a of document.querySelectorAll('.nav a')) a.click()`)
  await wait(400)
  const here = await js('location.hash')
  await press('Delete', 46); await press(' ', 32); await wait(150)
  assert.deepEqual(await js(`[location.hash, asked.length, document.querySelectorAll('.undo, video').length]`), [here, 0, 0])
})

test('播到最後會停；再按一次從頭開始', async () => {
  await watchFilm(TWO)
  await click('.round')
  await js(`${FILM}.currentTime = 11.6`)
  await until(`${FILM}.paused && document.querySelector('.film-time').textContent === '0:12 / 0:12'`, '停在最後')
  await click('.round')
  await until(`!${FILM}.paused && ${FILM}.currentTime < 3`, '從頭播')
})

test('兩端往內拉可以縮短：開頭靠到半秒一格，存好之後就是新的長度；沒存成會說原因、可以還原', async () => {
  await watchFilm(FOUR)
  const hidden = `getComputedStyle(document.querySelector('.film-save')).visibility === 'hidden'`
  assert.equal(await js(hidden), true, '沒動過就沒有儲存')
  await drag(await spot('.grip.l'), await spot('.reel-film', .21))
  await drag(await spot('.grip.r'), await spot('.reel-film', .8))
  await until(`document.querySelector('.film-time').textContent.endsWith(' / 0:07')`, '長度跟著變')
  const state = () => js(`(s => [s.getPropertyValue('--from'), s.getPropertyValue('--to'), document.querySelector('.reel').matches('.busy')])(document.querySelector('.reel').style)`)
  const [cutFrom, cutTo, held] = await state()
  assert.equal(held, false, '放開就算放開，不用等滑鼠再動')
  for (const place of ['.reel-film', '.film-save .quiet', '.screen']) await point(place)
  assert.deepEqual(await state(), [cutFrom, cutTo, false], '放開之後，滑鼠再動也不會跟著跑')
  assert.equal(await js(hidden), false)
  view.give['clips/trim'] = null
  await click('.film-save .btn:not(.quiet)')
  await until(`document.querySelector('.film-wrong').textContent`, '說原因')
  const [, sentCut] = await js('asked[0]')
  assert.equal(sentCut.name, FOUR.id); assert.equal(sentCut.from, 2.5); near(sentCut.to, 9.6, .05, '結尾')

  view.give['clips/trim'] = { ...FOUR, length: 7.1, version: 'b2', kills: [kill(.5, 'Garen'), kill(3.5, 'Lux')] }
  await click('.film-save .btn:not(.quiet)')
  await until(`document.querySelectorAll('.kill').length === 2`, '存好')
  assert.deepEqual(await js(`[document.querySelector('.film-time').textContent, document.querySelector('.film-wrong').textContent, ${FILM}.src.endsWith('/wide?v=b2'), document.querySelector('.reel').matches('.cut')]`), ['0:07 / 0:07', '', true, false])

  await drag(await spot('.grip.r'), await spot('.reel-film', .1))
  await until(`document.querySelector('.film-time').textContent.split(' / ')[1] === '0:02'`, '最短兩秒')
  await click('.film-save .quiet')
  assert.equal(await js(`document.querySelector('.reel').matches('.cut')`), false)
})

test('鍵盤、直式、音量；音量下一支照用', async () => {
  await watchFilm(TWO)
  await js(`document.querySelector('.reel').scrollIntoView()`)
  await click('.round')
  await until(`!${FILM}.paused`, '播')
  await press(' ', 32)
  await until(`${FILM}.paused`, '空白鍵暫停')
  await js(`${FILM}.currentTime = 4`); await click('.reel-film')
  await until(`Math.abs(${FILM}.currentTime - 6) < .3`, '點時間軸就跳過去')
  await press('ArrowRight', 39); await press('ArrowRight', 39); await press('ArrowLeft', 37)
  await until(`Math.abs(${FILM}.currentTime - 7) < .3`, '左右鍵')
  await click('.film-bar .seg label:last-of-type')
  await until(`document.querySelector('.screen').matches('.tall') && ${FILM}.src.includes('/tall?') && ${FILM}.videoHeight > ${FILM}.videoWidth`, '直式')
  await until(`Math.abs(${FILM}.currentTime - 7) < .3`, '換了還在同一秒')
  await js(`{ const v = document.querySelector('.volume'); v.value = .4; v.dispatchEvent(new Event('input')) } void 0`)
  await press('m', 77)
  assert.deepEqual(await js(`[${FILM}.volume, ${FILM}.muted]`), [.4, true])
  await watchFilm(FOUR)
  assert.deepEqual(await js(`[${FILM}.volume, ${FILM}.muted, ${FILM}.src.includes('/wide?')]`), [.4, false, true])
  await js(`localStorage.clear()`)
})

test('只有直式、影片不見了、播不出來', async () => {
  await watchFilm({ ...TWO, wide: false })
  assert.deepEqual(await js(`[document.querySelectorAll('.film-bar .seg').length, document.querySelector('.screen').matches('.tall')]`), [0, true])
  view.give.clips = list(TWO)
  await open(path(FIVE), '.empty h1')
  assert.equal(await js(`document.querySelector('.empty h1').textContent`), '這支影片已經不在了')
  await click('.empty .btn')
  await until(`!!document.querySelector('.clip')`, '看其他影片')
  view.pictures = false
  try {
    await open(path(TWO), '.screen-film')
    await until(`document.querySelector('.film-wrong').textContent === '這支影片打不開'`, '說打不開')
  } finally { view.pictures = true }
})

const restored = `!document.querySelector('.undo')`
test('按 Del 刪掉勾起來的，下面出現還原：按了就回來，Ctrl+Z 也行，換到別頁還在', async () => {
  await show(FOUR, TWO, FIVE)
  view.give['clips/delete'] = view.give['clips/restore'] = {}
  await press('Delete', 46)
  assert.deepEqual(await js('asked'), [], '沒有勾就什麼都不做')
  await click(`${card(TWO)} .clip-tick`)
  view.give.clips = list(FOUR, FIVE)
  await press('Delete', 46)
  await until(`document.querySelector('.undo strong')?.textContent === '已刪除'`, '出現還原')
  assert.deepEqual(await js(NAMES), ['雷茲四殺', '飛斯五殺'])
  view.give.clips = list(FOUR, TWO, FIVE)
  await click('.undo .btn')
  await until(`${restored} && document.querySelectorAll('.clip').length === 3`, '回來了')
  assert.deepEqual(await js('asked'), [['clips/delete', { names: [TWO.id] }], ['clips/restore', { names: [TWO.id] }]])

  for (const c of [FIVE, TWO]) await click(`${card(c)} .clip-tick`)
  view.give.clips = list(FOUR)
  await press('Delete', 46)
  await until(`document.querySelector('.undo strong')?.textContent === '已刪除 2 支'`, '一起刪')
  await js(`location.hash = '#/champions'`)
  await until(`!!document.querySelector('.rt-row')`, '換到別頁')
  assert.equal(await js(restored), false, '還在')
  await press('z', 90, { modifiers: 2 })
  await until(restored, '收起來')
  assert.deepEqual(await js('asked.at(-1)'), ['clips/restore', { names: [FIVE.id, TWO.id] }])
})

const PICKED = `[...document.querySelectorAll('.clip.on')].sort((a, b) => a.querySelector('.clip-tick b').textContent - b.querySelector('.clip-tick b').textContent).map(e => e.dataset.id)`, FRAME = `document.querySelector('.marquee')`
test('拖一個框：碰到的一次全部勾起來，從影片上開始拖也行；框縮回來就放掉，本來勾著的留著；放開之後可以一起刪、一起還原', async () => {
  await show(FOUR, TWO, FIVE, NEW)
  await click(`${card(NEW)} .clip-tick`)
  await js(`document.querySelector('#outlet').scrollTop = 0`)
  const [four, two] = [await spot(card(FOUR), .5, .5), await spot(card(TWO), .5, .5)], low = { x: two.x, y: (await spot(card(FIVE), .5, .3)).y }
  await hold(four, two)
  await until(`${PICKED}.join() === ${JSON.stringify([NEW.id, FOUR.id, TWO.id].join())}`, '碰到兩支')
  const sides = [Math.min(four.x, two.x), Math.min(four.y, two.y), Math.max(four.x, two.x), Math.max(four.y, two.y)]
  await until(`(r => [r.left, r.top, r.right, r.bottom].every((v, i) => Math.abs(v - ${JSON.stringify(sides)}[i]) <= 1))(${FRAME}.getBoundingClientRect())`, '框的四邊就在起點和滑鼠那裡')
  assert.equal(await js(`document.querySelectorAll('.clip-film').length`), 0, '框著的時候影片不會播')
  await pull(low)
  await until(`${PICKED}.length === 4`, '再往下拉')
  await pull({ x: four.x + 10, y: four.y + 10 })
  await until(`${PICKED}.join() === ${JSON.stringify([NEW.id, FOUR.id].join())}`, '縮回來')
  await pull(low); await drop(low)
  await until(`!${FRAME}`, '放開框就不見')
  assert.deepEqual(await js(`[${PICKED}, location.hash, document.querySelector('.clip-picked strong').textContent]`), [[NEW.id, FOUR.id, TWO.id, FIVE.id], '#/videos', '已選 4 支'])

  view.give['clips/delete'] = view.give['clips/restore'] = {}; view.give.clips = list()
  await press('Delete', 46)
  await until(`document.querySelector('.undo strong')?.textContent === '已刪除 4 支' && !!document.querySelector('.no-clips')`, '一起刪')
  view.give.clips = list(FOUR, TWO, FIVE, NEW)
  await click('.undo .btn')
  await until(`${restored} && document.querySelectorAll('.clip').length === 4`, '一起還原')
  assert.deepEqual(await js('asked'), [['clips/delete', { names: [NEW.id, FOUR.id, TWO.id, FIVE.id] }], ['clips/restore', { names: [NEW.id, FOUR.id, TWO.id, FIVE.id] }]])
})

test('框選完點一下空白就全部取消；點在影片的勾勾上只動那一支，捲動和拖下一個框不受影響', async () => {
  await show(FOUR, TWO, FIVE)
  const [four, two] = [await spot(card(FOUR), .5, .5), await spot(card(TWO), .5, .5)]
  // 每一格都看一下，最靠近右下角的那塊空白
  const blank = await js(`(() => { const o = document.querySelector('#outlet'); let at = null
    for (let y = 100; y < innerHeight - 20; y += 12) for (let x = 100; x < o.getBoundingClientRect().left + o.clientWidth - 10; x += 12) { const e = document.elementFromPoint(x, y); if (o.contains(e) && !e.closest('.clip, button, a, .clip-picked')) at = { x, y } }
    return at })()`)
  assert.ok(blank, '有空白的地方')
  const tap = async at => { await hold(at, at); await drop(at) }
  for (const spare of [blank, await spot('.day h2', .9, .5)]) {
    await hold(four, two); await drop(two)
    await until(`${PICKED}.length === 2 && !${FRAME}`, '框了兩支')
    await tap(spare)
    await until(`${PICKED}.length === 0 && document.querySelector('.clip-picked').hidden`, '取消')
    assert.equal(await js('location.hash'), '#/videos')
  }
  await hold(four, two); await drop(two)
  await until(`${PICKED}.length === 2 && !${FRAME}`, '再框一次')
  await click(`${card(TWO)} .clip-tick`)
  assert.deepEqual(await js(PICKED), [FOUR.id], '只放掉點到的那一支')
  assert.deepEqual(await js('asked'), [], '取消不會刪東西')
})

test('拖框：拖到一半按 Esc 就當作沒拖過；只移一點點還是點一下；按鈕和捲軸上不能拖；拖到最下面會自己捲', async () => {
  await show(FOUR, TWO, FIVE)
  const [four, two] = [await spot(card(FOUR), .5, .5), await spot(card(TWO), .5, .5)]
  await hold(four, two)
  await until(`${PICKED}.length === 2`, '碰到兩支')
  await press('Escape', 27)
  assert.deepEqual(await js(`[!!${FRAME}, ${PICKED}, location.hash]`), [false, [], '#/videos'], '沒有離開這一頁')
  await pull(four); await drop(four); await wait(60)
  assert.deepEqual(await js(`[${PICKED}, location.hash]`), [[], '#/videos'], '回到同一支上面才放開，也不算點到')
  await flick(four, two)
  await until(`${PICKED}.length === 2 && !${FRAME}`, '甩很快也算')
  await press('Escape', 27)
  await click(`${card(TWO)} .clip-tick`)
  assert.deepEqual(await js(PICKED), [TWO.id], '接下來的點擊照常有用')
  await press('Escape', 27)

  await point(card(FOUR))
  const star = await spot(`${card(FOUR)} .star`), edge = await js(`(o => ({ x: o.clientWidth + (o.offsetWidth - o.clientWidth) / 2, y: 300 }))(document.querySelector('#outlet'))`)
  for (const from of [star, ...(edge.x > await js(`document.querySelector('#outlet').clientWidth`) ? [edge] : [])]) {
    await hold(from, two)
    assert.equal(await js(`!!${FRAME}`), false, '這裡不能拖')
    await drop({ x: 5, y: 890 })
  }

  await show(...Array.from({ length: 14 }, (_, i) => ({ ...TWO, id: `第${i}支`, at: at(i, 19) })))
  await js(`document.querySelector('#outlet').scrollTop = 0`)
  const first = await spot('.clip', .5, .5), low = { x: first.x + 60, y: await js('innerHeight - 4') }
  await hold(first, low)
  await until(`${PICKED}.length === 14`, '一路捲到底')
  await until(`(o => o.scrollTop > 200 && o.scrollTop + o.clientHeight > o.scrollHeight - 2)(document.querySelector('#outlet'))`, '捲到底')
  await drop(low)
  assert.equal(await js(`document.querySelector('.clip-picked strong').textContent`), '已選 14 支')
  // 滑鼠還停在下緣：放開就真的停了，往上捲回去不會又自己捲下來，背後也沒有東西一格一格在跑
  const after = await js(`(async () => {
    const out = document.querySelector('#outlet'), real = window.requestAnimationFrame
    let frames = 0
    window.requestAnimationFrame = f => (frames++, real(f))
    out.scrollTop = 40
    await new Promise(r => setTimeout(r, 400))
    window.requestAnimationFrame = real
    return [Math.round(out.scrollTop), frames, ${PICKED}.length]
  })()`)
  assert.deepEqual(after, [40, 0, 14], '捲到哪裡、又畫了幾格、勾著幾支')
  await press('Escape', 27)
  await until(`${PICKED}.length === 0`, '按 Esc 全部放掉')

  await show(FOUR, TWO)
  const at4 = await spot(card(FOUR), .5, .5)
  await drag(at4, { x: at4.x + 3, y: at4.y + 2 })
  await until(`!!document.querySelector('.film')`, '只移一點點，還是打開')
  await show(FOUR, TWO)
  await click(`${card(FOUR)} .clip-open`, { modifiers: 2 })
  assert.deepEqual(await js(`[${PICKED}, location.hash]`), [[FOUR.id], '#/videos'], '按著 Ctrl 點是勾選')
})

test('還原不了會說原因，不會一直掛在那裡；有一支刪不掉，刪掉的那支照樣可以還原', async () => {
  await show(FOUR, TWO)
  view.give['clips/delete'] = {}; view.give['clips/restore'] = null; view.give.clips = list(FOUR)
  await click(`${card(TWO)} .clip-tick`)
  await press('Delete', 46)
  await until(`!!document.querySelector('.undo .btn')`, '出現還原')
  await click('.undo .btn')
  await until(`!document.querySelector('.undo .btn') && document.querySelector('.undo strong').textContent !== '已刪除'`, '說原因')
  await until(restored, '自己收起來')

  await show(FOUR, TWO)
  view.give['clips/delete'] = null; view.give['clips/restore'] = {}; view.give.clips = list(TWO)
  for (const c of [FOUR, TWO]) await click(`${card(c)} .clip-tick`)
  await press('Delete', 46)
  await until(`!document.querySelector('.videos .problem').hidden && !!document.querySelector('.undo')`, '說有一支刪不掉')
  assert.deepEqual([await js(NAMES), await js(`document.querySelector('.undo strong').textContent`)], [['雷茲雙殺'], '已刪除'])
  await click('.undo .btn')
  await until(restored, '收起來')
  assert.deepEqual(await js('asked.at(-1)'), ['clips/restore', { names: [FOUR.id] }])
})

test('刪了馬上又回來（還原按得很快，或其實刪不掉）：正在化掉的那一格留下來，不會跟著不見', async () => {
  look = { motion: 'on' }
  try {
    await show(FOUR, TWO)
    view.give['clips/delete'] = {}   // 清單還是兩支
    await click(`${card(TWO)} .clip-tick`)
    await point()   // 停在上面的話影片會自己播，就不會有都動完的時候
    await press('Delete', 46)
    await until(`document.querySelectorAll('.game-clips .clip').length === 2`, '又回來了')
    await wait(700)
    await until(`!document.querySelector('.videos').getAnimations({ subtree: true }).some(a => a.playState === 'running')`, '都動完')
    assert.deepEqual(await js(`[${NAMES}, document.querySelectorAll('.gone').length, [...document.querySelectorAll('.clip')].map(e => [e.getAttribute('style'), getComputedStyle(e).opacity].join())]`), [['雷茲四殺', '雷茲雙殺'], 0, [',1', ',1']])
  } finally { look = {} }
})

test('看影片時按 Del 就刪掉這一支，回清單、可以還原；全螢幕、剛拉過音量也一樣；在搜尋框裡按的不算', async () => {
  for (const before of ['', 'full', 'volume']) {
    await show(FOUR, TWO)
    view.give['clips/delete'] = view.give['clips/restore'] = {}
    await click(`${card(TWO)} .clip-open`)
    await until(`${FILM}?.readyState >= 2`, '打開')
    if (before === 'full') { await press('f', 70); await until(`document.querySelector('.film').matches('.full') && !document.querySelector('.curtain')`, '全螢幕') }
    if (before === 'volume') await js(`document.querySelector('.volume').focus()`)
    view.give.clips = list(FOUR)
    await press('Delete', 46)
    await until(`location.hash === '#/videos' && document.querySelectorAll('.clip').length === 1 && !!document.querySelector('.undo') && !document.querySelector('.film')`, `刪掉（${before || '平常'}）`)
    assert.deepEqual(await js('asked'), [['clips/delete', { names: [TWO.id] }]])
    view.give.clips = list(FOUR, TWO)
    await press('z', 90, { modifiers: 2 })
    await until(`${restored} && document.querySelectorAll('.clip').length === 2`, '還原')
  }
  await click(`${card(TWO)} .clip-tick`)
  await click('.find')
  await until(`!!document.querySelector('.finder[open]')`, '打開搜尋')
  await type('#q', '雷茲')
  await press('Delete', 46); await press('z', 90, { modifiers: 2 }); await wait(100)
  assert.equal((await js('asked')).length, 2, '在打字，沒有刪也沒有還原')
})

test('還原那一條：底下的線走完就收起來，滑鼠停在上面時線不走', async () => {
  look = { motion: 'on' }
  try {
    await show(FOUR, TWO)
    view.give['clips/delete'] = {}; view.give.clips = list(FOUR)
    await click(`${card(TWO)} .clip-tick`)
    await press('Delete', 46)
    await until(`document.querySelector('.undo') && document.querySelector('.clip-picked').hidden && !document.querySelector('.undo').getAnimations().length`, '出現')
    const line = `document.querySelector('.undo > i').getAnimations()[0]`
    await point('.undo strong')
    assert.equal(await js(`${line}.playState`), 'paused')
    const at = await js(`${line}.currentTime`)
    await wait(300)
    assert.equal(await js(`${line}.currentTime`), at, '停住了')
    await point()
    assert.equal(await js(`${line}.playState`), 'running')
    await wait(4500)
    await until(restored, '走完就收起來')
  } finally { look = {} }
})

test('沒有 ffmpeg：設定頁和影片頁有一顆下載，按了看得到進度，裝好自己收起來；裝過的人看不到', async () => {
  const need = { size: 95, part: null, problem: null, waits: false }, seen = s => js(`document.querySelector('${s}')?.checkVisibility() ?? false`), says = () => js(`document.querySelector('#set-ffmpeg [role="status"]').innerText.replace(/\\s+/g, ' ').trim()`)
  view.give.clips = list(FOUR)
  await open('#/settings', '#clips')
  assert.equal(await seen('#set-ffmpeg'), false, '裝過的看不到')
  view.give.clips = { ...list(FOUR), tool: need }
  view.give['clips/tool'] = {}
  await open('#/settings', '#set-ffmpeg .btn')
  await watch()
  assert.equal(await says(), '下載 95 MB')
  await click('#set-ffmpeg .btn')
  assert.deepEqual([await js('asked'), await says()], [[['clips/tool', {}]], '0%'])
  await tell('tool', { tool: { ...need, part: .428 } })
  assert.equal(await says(), '42%')
  await tell('tool', { tool: { ...need, waits: true } })
  assert.deepEqual([await says(), await seen('#set-ffmpeg .btn')], ['打完會自己接著下載', false])
  await tell('tool', { tool: { ...need, problem: '下載到一半斷了，再按一次會接著下載。' } })
  assert.equal(await says(), '下載到一半斷了，再按一次會接著下載。 再試一次')
  await tell('tool', { tool: null })
  assert.equal(await says(), '裝好了')
  await until(`!document.querySelector('#set-ffmpeg').checkVisibility()`, '收起來')

  await open('#/videos', '.clip')
  assert.equal(await seen('.need'), false, '沒有打開自動剪片的人不用看到')
  await open('#/videos', '.clip', { clips: true })
  assert.equal(await seen('.need .btn'), true)
  view.give.clips = { ...list(FOUR), tool: null }
  await tell('tool', { tool: null }); await tell('clips')
  await until(`!document.querySelector('.need').checkVisibility()`, '裝好就收起來')
})

test('刪掉正在看的：回到清單；打開資料夾會說是哪一支', async () => {
  await show(FOUR, TWO)
  await click(`${card(TWO)} .clip-open`)
  await until(`!!${FILM}`, '打開')
  view.give['clips/open'] = view.give['clips/delete'] = {}
  await click('.film-acts .textlink')
  view.give.clips = list(FOUR)
  await click('.film-acts .textlink:last-child')
  await until(`location.hash === '#/videos' && document.querySelectorAll('.clip').length === 1`, '回到清單')
  assert.deepEqual(await js('asked'), [['clips/open', { name: TWO.id, tall: false }], ['clips/delete', { names: [TWO.id] }]])
})

test('設定：幾連殺以上才剪、存在哪裡、錄誰的聲音、解析度、最多留多少', async () => {
  view.give.clips = { ...list(), problem: '硬碟快滿了' }
  await open('#/settings', '#clips')
  const ROWS = `[...document.querySelectorAll('#clips .sounds label')].map(e => (e.querySelector('input').checked ? '✓' : '') + e.textContent)`
  assert.deepEqual(await js(`[...document.querySelectorAll('#clips .set-row:not([hidden]) strong')].map(e => e.textContent)`), ['打完自動剪出精彩片段', '幾連殺以上才剪', '解析度', '錄誰的聲音', '影片存在哪裡', '最多留多少'])
  assert.deepEqual(await js(ROWS), ['✓LOL 遊戲', '麥克風', 'Discord', '影片 - Google Chrome', 'Spotify'])
  assert.deepEqual(await js(`[document.querySelector('#set-clips input').checked, document.querySelector('.set-place span').textContent, document.querySelector('.set-place span').title, document.querySelector('#clips .problem').innerText]`), [false, '影片\\霜線剪片', 'D:\\影片\\霜線剪片', '硬碟快滿了'])
  await click('#set-clips input')
  await wait(150)   // 打開之後，下面的清單會重畫一次
  await click('#clips .sounds label:nth-child(3) input')
  await click('#clips .sounds label:nth-child(2) input')
  await click('#clips .sounds label:nth-child(1) input')
  assert.deepEqual(await js(`[...document.querySelectorAll('#set-clipStreak label')].map(e => e.textContent + (e.previousElementSibling.checked ? '✓' : ''))`), ['都要', '雙殺✓', '三殺', '四殺', '五殺'])
  await click('#set-clipStreak label:nth-of-type(3)')
  await click('#set-clipHeight label:last-of-type')
  await click('#set-clipLimit label:last-of-type')
  await wait(100)
  assert.deepEqual(saved, [{ clips: true }, { clipSounds: ['League of Legends', 'Discord'] }, { clipMic: true }, { clipSounds: ['Discord'] }, { clipStreak: 3 }, { clipHeight: 2160 }, { clipLimit: 0 }])
  await click('#set-clipFolder .btn')
  assert.equal((await sent()).at(-1).type, 'clipFolder')
  view.give.clips = { ...list(), folder: 'E:\\放這裡' }
  await tell('settings', { clipFolders: ['E:\\放這裡'] })
  await until(`document.querySelector('.set-place span').textContent === 'E:\\\\放這裡'`, '換了資料夾')
  assert.equal(await js(`document.querySelector('#clips .problem').hidden`), true)
})

test('搜尋：影片頁和每個設定都直接到，返回是原本那一頁，不是搜尋', async () => {
  view.give.clips = list(FOUR)
  for (const [words, name, ready] of [['剪片', '影片', '.clip'], ['精彩片段', '打完自動剪出精彩片段', '#set-clips'], ['ffmpeg', '打完自動剪出精彩片段', '#set-clips'], ['三殺', '幾連殺以上才剪', '#set-clipStreak'], ['存在哪', '影片存在哪裡', '#set-clipFolder'], ['錄誰', '影片錄誰的聲音', '#set-clipSounds'], ['1080', '影片解析度', '#set-clipHeight'], ['最多留', '影片最多留多少', '#set-clipLimit']]) {
    await size(1240, 420)
    await open('#/champions', '.rt-row')
    await click('.find')
    await until(`!!document.querySelector('.finder[open]')`, '搜尋')
    await type('#q', words)
    assert.equal(await js(`document.querySelector('.find-row span').textContent`), name)
    await click('.find-row')
    await until(`(() => { const r = document.querySelector('${ready}')?.getBoundingClientRect(); return r && r.top >= 0 && r.top < innerHeight })()`, `跳到${name}`)
    assert.deepEqual(await js(`[document.querySelector('.finder').open, history.state.from]`), [false, null])
    await js(`history.back()`)
    await until(`!!document.querySelector('.rt-row')`, '回到原本那一頁')
  }
  await size(1240)
})

test('小視窗的標題列也到得了影片', async () => {
  view.give.clips = list(FOUR)
  await size(460)
  await open('#/live', '#titlebar .at-videos')
  await click('#titlebar .at-videos')
  await until(`!!document.querySelector('.clip')`, '影片頁')
  await size(1240)
})

test('每一種寬度都不會擠破', async () => {
  delete view.give.clips
  await fits([['live_cards', '#/videos', '.clip'], ['live_cards', '#/videos/2026-12-24_2132_%E9%9B%B7%E8%8C%B2_%E5%9B%9B%E6%AE%BA', '.kill'], ['live_cards', '#/settings', '#clips']])
})

test('整輪下來頁面沒有出錯', () => assert.deepEqual(errors, []))
