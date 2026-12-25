// 接成一支：勾的順序、預覽、挑轉場、配樂、匯出。影片和歌都是合成的，不是遊戲畫面，也不是任何人的歌
import { test } from 'node:test'
import assert from 'node:assert/strict'
import { view, errors, js, until, open, click, press, wait, size, tell, sent, watch, point, spot, drag, wheel, squeezed, WIDTHS, calm } from './edge.mjs'

const clip = (id, champion, name, label, streak, hour, more) => ({ id, champion, name, label, streak, at: `2026-12-24T${hour}:05:00`, length: 12, star: false, kills: [{ at: 8, champion: 'Garen' }], match: `2026-12-24_${hour}00_${name}`, parts: [], wide: true, tall: true, version: 'a1', ...more })
const A = clip('飛斯_四殺', 'Fizz', '飛斯', '四殺', 4, 21), B = clip('雷茲_三殺', 'Ryze', '雷茲', '三殺', 3, 20), C = clip('雷茲_雙殺', 'Ryze', '雷茲', '雙殺', 2, 20), D = clip('雷茲_單殺', 'Ryze', '雷茲', '單殺', 1, 20)
const ALBUM = clip('合輯_3段', '', '合輯', '3 段', 0, 22, { parts: ['Annie', 'Olaf', 'Galio'], match: '', star: true })
const list = (...clips) => ({ problem: null, folder: 'D:\\影片\\霜線剪片', joining: null, clips })
const SONGS = [{ id: '第一首.wav', name: '第一首', version: '1' }, { id: '第二首.wav', name: '第二首', version: '1' }]
const card = c => `.clip[data-id="${c.id}"]`
const ORDER = `[...document.querySelectorAll('.montage-film')].map(e => e.getAttribute('aria-label'))`
const JOINS = `[...document.querySelectorAll('.montage-join')].map(e => e.title)`
const TIME = `document.querySelector('.film-time').textContent`
// 下面那一排現在是哪一種。換的那一瞬間兩種都還看得到，等換完才算
const DECK = `(all => all.length === 1 && all[0].classList[0])([...document.querySelectorAll('.montage-deck > *')].filter(e => getComputedStyle(e).visibility === 'visible'))`
const KEPT = `JSON.parse(localStorage.getItem('mix'))`
const mids = async () => { const x = await js(`[...document.querySelectorAll('.montage-film')].map(e => { const r = e.getBoundingClientRect(); return [r.left, r.right, (r.top + r.bottom) / 2 + 8] })`); return x }
let look = {}
/** 直接從影片頁勾起來進去，跟使用者走一樣的路 */
async function enter(...picks) {
  view.give.clips ??= list(A, B, C, D); view.give.songs ??= SONGS
  await open('#/videos', '.clip', look)
  for (const c of picks) { await point(card(c)); await click(`${card(c)} .clip-tick`) }
  await click('.clip-picked .btn:last-child')
  await until(`document.querySelectorAll('.montage-film').length === ${picks.length} && document.querySelector('.montage-strip i')`, '接片的畫面')
  await watch()
}
/** 點第幾個圓鈕，選第幾種轉場 */
async function pick(join, cut) {
  if (await js(`!document.querySelector('.montage-join:nth-of-type(${join})').matches('.open')`)) await click(`.montage-join:nth-of-type(${join})`)
  await until(`${DECK} === 'montage-cuts'`, '挑轉場')
  await click(`.cut:nth-child(${cut})`)
}
const reset = () => { for (const k of ['clips', 'songs', 'clips/join', 'clips/unjoin']) delete view.give[k] }

test('勾的順序就是接的順序，格子上寫著第幾個；只勾一支不能接', async () => {
  reset(); view.give.clips = list(A, B, C, D); view.give.songs = SONGS
  await open('#/videos', '.clip')
  await point(card(B)); await click(`${card(B)} .clip-tick`)
  assert.equal(await js(`document.querySelector('.clip-picked .btn:last-child').checkVisibility()`), false, '一支沒有東西可以接')
  await point(card(A)); await click(`${card(A)} .clip-tick`)
  await point(card(D)); await click(`${card(D)} .clip-tick`)
  assert.deepEqual(await js(`[...document.querySelectorAll('.clip.on')].map(e => e.dataset.id + e.querySelector('.clip-tick').textContent).sort()`), [`${A.id}2`, `${B.id}1`, `${D.id}3`].sort())
  await click(`${card(B)} .clip-tick`)
  assert.deepEqual(await js(`[...document.querySelectorAll('.clip.on')].map(e => e.dataset.id + e.querySelector('.clip-tick').textContent).sort()`), [`${A.id}1`, `${D.id}2`].sort(), '拿掉前面的，後面的往前遞補')
})

test('進去就照順序排好，預設淡化；返回時勾的還在，多勾一支再進去，挑好的轉場還在', async () => {
  await enter(B, A, C)
  assert.deepEqual(await js(ORDER), ['雷茲三殺', '飛斯四殺', '雷茲雙殺'])
  assert.deepEqual(await js(JOINS), ['淡化', '淡化'])
  assert.equal(await js(TIME), '0:00 / 0:35', '36 秒，兩次轉場各疊 0.7 秒')
  assert.equal(await js(`document.querySelector('#nav [aria-current]').textContent`), '影片')
  await pick(1, 3)
  await click('.back')
  await until(`location.hash === '#/videos' && document.querySelectorAll('.clip.on').length === 3`, '回到影片頁，勾的還在')
  assert.equal(await js(`document.querySelector('.clip-picked strong').textContent`), '已選 3 支')
  await point(card(D)); await click(`${card(D)} .clip-tick`)
  await click('.clip-picked .btn:last-child')
  await until(`document.querySelectorAll('.montage-film').length === 4`, '四段')
  assert.deepEqual(await js(JOINS), ['柔光', '柔光', '柔光'])
  await click('.back')
  await until(`document.querySelectorAll('.clip.on').length === 4`, '回到影片頁')
  await click('.clip-picked .btn')   // 取消，重新勾：從頭來過
  for (const c of [A, B]) { await point(card(c)); await click(`${card(c)} .clip-tick`) }
  await click('.clip-picked .btn:last-child')
  await until(`document.querySelectorAll('.montage-film').length === 2`, '兩段')
  assert.deepEqual(await js(JOINS), ['淡化'])
})

test('挑轉場：六種，每一段都用；關掉開關就只改這一個；選了就在上面放一次；Esc 收起來', async () => {
  await enter(A, B, C)
  assert.equal(await js(DECK), 'montage-songs')
  await click('.montage-join:nth-of-type(1)')
  await until(`${DECK} === 'montage-cuts'`, '挑轉場')
  assert.deepEqual(await js(`[...document.querySelectorAll('.cut')].map(e => e.textContent)`), ['淡化', '柔焦', '柔光', '暗場', '化開', '直接切'])
  assert.deepEqual(await js(`[...document.querySelectorAll('.cut')].map(e => e.ariaChecked)`), ['true', 'false', 'false', 'false', 'false', 'false'])
  assert.equal(await js(`document.querySelector('.montage-join').ariaExpanded`), 'true')
  await click('.cut:nth-child(5)')
  assert.deepEqual(await js(JOINS), ['化開', '化開'])
  await click('.cut-all .toggle')
  await click('.cut:nth-child(6)')
  assert.deepEqual(await js(JOINS), ['直接切', '化開'])
  assert.deepEqual(await js(`${KEPT}.cuts`), ['none', 'open'])
  assert.equal(await js(TIME), '0:00 / 0:35')
  await press('Escape', 27)
  await until(`${DECK} === 'montage-songs'`, '收起來')
  assert.equal(await js(`document.querySelectorAll('.montage-join.open').length`), 0)
  await click('.montage-join')
  assert.equal(await js(`document.querySelector('.cut-all input').checked`), false, '兩個不一樣，開關就是關的')
  await click('.montage-join')
  await until(`${DECK} === 'montage-songs'`, '再按一次圓鈕也會收起來')
})

test('換看另一個圓鈕，示範還是只有一份在跑；封面不見了也打得開', async () => {
  look = { motion: 'on' }
  await enter(A, B, C)
  look = {}
  for (const n of [1, 2, 1, 2]) { await click(`.montage-join:nth-of-type(${n})`); await until(`document.querySelector('.montage-join:nth-of-type(${n})').matches('.open') && ${DECK} === 'montage-cuts'`, '挑轉場'); await wait(150) }
  await js(`{ window.drawn = window.frames = 0; const old = WebGL2RenderingContext.prototype.drawArrays; WebGL2RenderingContext.prototype.drawArrays = function (...a) { drawn++; return old.apply(this, a) }; (function f() { frames++; requestAnimationFrame(f) })() } void 0`)
  await wait(400)
  const each = await js(`drawn / frames`)
  assert.ok(each > 4 && each < 7.5, `六格各畫一次，現在一次畫了 ${each} 格`)
})

test('選了轉場就從交接前面放到後面停住；畫面真的有在混', async () => {
  look = { motion: 'on' }
  await enter(A, B)
  look = {}
  await until(`!document.querySelector('.montage-sweep').children.length`, '進場動畫收掉')
  await click('.montage-join')
  await until(`${DECK} === 'montage-cuts'`, '挑轉場')
  const pixels = i => js(`(() => { const c = document.querySelectorAll('.cut canvas')[${i}]; return c.getContext('2d').getImageData(0, 0, 320, 180).data.some(v => v > 20 && v < 255) })()`)
  assert.ok(await pixels(0), '小樣有畫面')
  await click('.cut:nth-child(4)')
  await until(`document.querySelector('.round').ariaLabel === '暫停'`, '自己放起來')
  assert.match(await js(TIME), /^0:1[01] /, '從交接前面一點點開始')
  await until(`document.querySelector('.round').ariaLabel === '播放'`, '放完自己停')
  assert.match(await js(TIME), /^0:1[23] /)
  assert.ok(await js(`document.querySelectorAll('.montage-shelf video').length`) <= 3)
})

test('開打就停下來，什麼都不再畫', async () => {
  look = { motion: 'on' }
  await enter(A, B)
  look = {}
  await click('.montage-join')
  await until(`${DECK} === 'montage-cuts'`, '挑轉場')
  await press(' ', 32)
  await until(`document.querySelector('.round').ariaLabel === '暫停'`, '在播')
  await tell('live', { phase: 'game' })
  await until(`document.querySelector('.round').ariaLabel === '播放' && ${DECK} === 'montage-songs'`, '停下來')
  await wait(900)   // 收起來的動畫
  await js(`{ window.drawn = 0; const old = WebGL2RenderingContext.prototype.drawArrays; WebGL2RenderingContext.prototype.drawArrays = function (...a) { drawn++; return old.apply(this, a) } } void 0`)
  await wait(300)
  assert.equal(await js('drawn'), 0)
})

test('播放：一段接一段，只開著附近的影片；播完停住，再按從頭開始；鍵盤也能跳', async () => {
  await enter(A, B, C, D)
  assert.equal(await js(`document.querySelectorAll('.montage-shelf video').length`), 2, '一開始只開第一段和下一段')
  const [, second, third] = await mids()
  await click('.montage-film:nth-of-type(3)')
  assert.match(await js(TIME), /^0:2[789] /, '按一下就跳到那裡')
  assert.equal(await js(`document.querySelectorAll('.montage-shelf video').length`), 3)
  await js(`document.querySelector('.montage-film:nth-of-type(3)').blur()`)
  for (let i = 0; i < 4; i++) await press('ArrowLeft', 37)
  assert.match(await js(TIME), /^0:2[345] /)
  const head = async () => (await spot('.montage-head b', .5, 0)).x
  const x = await head()
  assert.ok(x > second[1] - 1 && x < third[0] + (third[1] - third[0]) / 2, '白線在第三段前半')
  for (let i = 0; i < 40; i++) await press('ArrowRight', 39)
  assert.match(await js(TIME), /^0:46 \/ 0:46/)
  await press(' ', 32)
  await until(`document.querySelector('.round').ariaLabel === '暫停' && /^0:00/.test(${TIME})`, '從頭開始')
  await press(' ', 32)
  assert.equal(await js(`document.querySelector('.round').ariaLabel`), '播放')
})

test('看過後面再跳回前面播，接到下一段還是從頭開始', async () => {
  await enter(A, B, C)
  await click('.montage-film:nth-of-type(2)')
  assert.match(await js(TIME), /^0:1[67] /)
  const late = await spot('.montage-film:nth-of-type(1)', .86, .7)
  await drag(late, late)   // 按一下，直接跳回第一段的後面
  await js(`document.activeElement.blur()`)
  assert.match(await js(TIME), /^0:(09|10) /)
  await js(`{ window.trail = new Set(); (function f() { trail.add(${TIME}.slice(0, 4)); if (location.hash === '#/videos/mix') requestAnimationFrame(f) })() } void 0`)
  await press(' ', 32)
  await until(`[...trail].some(t => t > '0:12')`, '播到第二段')   // 看記下來的，不看畫面：畫面剛換的那一瞬間還沒記到
  assert.deepEqual((await js(`[...trail]`)).filter(t => t !== '0:09').slice(0, 4), ['0:10', '0:11', '0:12', '0:13'])
  await press(' ', 32)
})

test('很快地連按叉叉：剩下的轉場對得上，最少留一段', async () => {
  look = { motion: 'on' }
  await enter(A, B, C, D)
  look = {}
  await click('.montage-join:nth-of-type(1)')
  await until(`${DECK} === 'montage-cuts'`, '挑轉場')
  await click('.cut-all')
  for (const n of [1, 2, 3]) await pick(n, n + 1)
  assert.deepEqual(await js(JOINS), ['柔焦', '柔光', '暗場'])
  await click('.cut-end .textlink')
  await js(`[...document.querySelectorAll('.montage-off')].slice(0, 2).forEach(b => b.click())`)
  await until(`document.querySelectorAll('.montage-film').length === 2`, '拿掉兩段')
  assert.deepEqual(await js(`[${ORDER}, ${JOINS}]`), [['雷茲雙殺', '雷茲單殺'], ['暗場']])
  await js(`document.querySelectorAll('.montage-off').forEach(b => b.click())`)
  await until(`document.querySelectorAll('.montage-film').length === 1`, '留一段')
  await wait(500)
  assert.deepEqual(await js(ORDER), ['雷茲單殺'])
})

test('拖著換順序、鍵盤換順序、拿掉一段；最後一段拿不掉', async () => {
  await enter(A, B, C)
  let [a, , c] = await mids()
  await drag({ x: (a[0] + a[1]) / 2, y: a[2] }, { x: (c[0] + c[1]) / 2 + 30, y: a[2] })
  assert.deepEqual(await js(ORDER), ['雷茲三殺', '雷茲雙殺', '飛斯四殺'])
  assert.equal(await js(`document.querySelectorAll('.montage-film.held').length`), 0)
  assert.equal(await js(`document.querySelector('.montage-film[style*="translate"]')?.style.translate || ''`), '')
  await js(`document.querySelector('.montage-film').focus()`)
  await js(`document.activeElement.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight', shiftKey: true, bubbles: true, cancelable: true }))`)
  assert.deepEqual(await js(ORDER), ['雷茲雙殺', '雷茲三殺', '飛斯四殺'])
  assert.equal(await js(`document.activeElement.getAttribute('aria-label')`), '雷茲三殺', '焦點跟著那一段走')
  await press('Delete', 46)
  assert.deepEqual(await js(ORDER), ['雷茲雙殺', '飛斯四殺'])
  assert.equal(await js(TIME.replace('.textContent', '.lastChild.data')), ' / 0:23')
  await point('.montage-film'); await click('.montage-film .montage-off')
  assert.deepEqual(await js(ORDER), ['飛斯四殺'])
  assert.deepEqual(await js(JOINS), [])
  await js(`document.querySelector('.montage-film').focus()`); await press('Delete', 46)
  assert.deepEqual(await js(ORDER), ['飛斯四殺'], '至少留一段')
  assert.equal(await js(`document.querySelector('.film-acts .btn').disabled`), true, '只剩一段沒東西接')
})

test('歌很多的時候：滾輪和按住拖都能左右捲，拖完不會選到歌，還有歌的那一側淡出去', async () => {
  reset(); view.give.songs = Array.from({ length: 20 }, (_, i) => ({ ...SONGS[i % 2], name: `第 ${i + 1} 首` }))
  await enter(A, B)
  const LEFT = `Math.round(document.querySelector('.montage-songs').scrollLeft)`, SIDES = `['more-left', 'more-right'].map(c => document.querySelector('.montage-songs').classList.contains(c))`, END = `(e => Math.round(e.scrollWidth - e.clientWidth))(document.querySelector('.montage-songs'))`
  for (const width of [1240, 460]) {
    await size(width)
    await js(`document.querySelector('.montage-songs').scrollIntoView({ block: 'center' }); document.querySelector('.montage-songs').scrollLeft = 0`)
    await until(`${SIDES}.join() === 'false,true'`, '一開始右邊還有')
    assert.equal(await js(`document.querySelector('.montage-songs').clientHeight`), 84, '整格都看得到')
    const middle = await spot('.montage-songs'), page = await js(`document.querySelector('#outlet').scrollTop`)
    await wheel(middle, 200)
    await until(`${LEFT} === 200`, '滾輪往下是往右')
    await wheel(middle, 100); await wheel(middle, 100)
    await until(`${LEFT} === 400`, '連續滾不會少算')
    assert.deepEqual(await js(SIDES), [true, true])
    assert.equal(await js(`document.querySelector('#outlet').scrollTop`), page, '整頁不跟著捲')
    await drag(middle, { x: middle.x - 150, y: middle.y })
    await until(`${LEFT} === 550`, '往左拖就往右走')
    await drag({ x: middle.x - 100, y: middle.y }, { x: middle.x + 100, y: middle.y })
    await until(`${LEFT} === 350`, '往右拖回來')
    await wait(150)
    assert.deepEqual(await js(`[${DECK}, !!document.querySelector('.tune.on'), !!document.querySelector('.montage-songs.held')]`), ['montage-songs', false, false], '拖不算選')
    await wheel(middle, 1e5)
    await until(`${LEFT} === ${END} && ${SIDES}.join() === 'true,false'`, '捲到最後一首')
  }
  await size(1240)
  await click('.tune:last-child')
  await until(`${DECK} === 'montage-song'`, '拖過之後還是點得到')
  view.give.songs = SONGS
  await enter(A, B)
  assert.deepEqual(await js(SIDES), [false, false], '放得下就不淡')
  reset()
})

test('配樂：選了就放、畫出波形；左右拖換一段；換一首、不要音樂', async () => {
  await enter(A, B)
  assert.deepEqual(await js(`[...document.querySelectorAll('.tune strong')].map(e => e.textContent)`), ['從電腦選', 'LoL 官方免費歌', '第一首', '第二首'])
  await until(`[...document.querySelectorAll('.tune .num')].every(e => e.textContent === '0:40')`, '寫著多長')
  await click('.tune:nth-child(3)')
  await until(`${DECK} === 'montage-song' && document.querySelector('.round').ariaLabel === '暫停'`, '選了就放')
  const inked = `(() => { const c = document.querySelector('.montage-wave'), d = c.getContext('2d').getImageData(0, 0, c.width, c.height).data; let n = 0; for (let i = 3; i < d.length; i += 4) if (d[i]) n++; return n / (d.length / 4) })()`
  await until(`${inked} > .12`, '畫出波形')
  await press(' ', 32)
  const r = await spot('.montage-tune', .7)
  await drag(r, { x: r.x - 300, y: r.y })
  const from = await js(`${KEPT}.from`)
  assert.ok(from > 5 && from < 16.8, `從 ${from} 秒開始`)
  assert.match(await js(`document.querySelector('.montage-tune').ariaValueText`), /從 0:\d\d 開始/)
  await drag({ x: r.x - 300, y: r.y }, { x: r.x + 400, y: r.y })
  assert.equal(await js(`${KEPT}.from`), 0, '拉過頭就停在最前面')
  await click('.montage-acts .textlink')
  await until(`${DECK} === 'montage-songs' && document.querySelector('.tune.on')?.textContent.includes('第一首')`, '換一首')
  await click('.tune:nth-child(4)')
  await until(`document.querySelector('.montage-song > strong').textContent === '第二首'`, '換成第二首')
  await click('.montage-acts .textlink:last-child')
  await until(`${DECK} === 'montage-songs' && !document.querySelector('.tune.on')`, '不要音樂')
  assert.equal(await js(`${KEPT}.song`), null)
})

test('選了歌按返回，再進來歌還在、從同一個地方開始；歌不見了就回到挑歌', async () => {
  await enter(A, B)
  await click('.tune:nth-child(3)')
  await until(`${DECK} === 'montage-song' && document.querySelector('.round').ariaLabel === '暫停'`, '選好歌')
  await press(' ', 32)
  const r = await spot('.montage-tune', .7)
  await drag(r, { x: r.x - 250, y: r.y })
  const from = await js(`${KEPT}.from`)
  assert.ok(from > 1)
  const again = async () => {
    await click('.back')
    await until(`location.hash === '#/videos' && document.querySelectorAll('.clip.on').length === 2`, '回到影片頁')
    await click('.clip-picked .btn:last-child')
  }
  await again()
  await until(`${DECK} === 'montage-song' && document.querySelector('.montage-song > strong').textContent === '第一首'`, '歌還在')
  assert.deepEqual(await js(`[${KEPT}.from, ${KEPT}.song]`), [from, '第一首.wav'])
  view.give.songs = SONGS.slice(1)
  await again()
  await until(`${DECK} === 'montage-songs' && document.querySelectorAll('.tune').length === 3`, '回到挑歌')
})

test('挑到一半關掉視窗，下次打開還是挑好的樣子', async () => {
  reset()
  await enter(B, A)
  await click('.tune:nth-child(3)')
  await until(`${KEPT}.song === '第一首.wav'`, '選好歌')
  await pick(1, 5)
  await until(`${KEPT}.cuts[0] === 'open'`, '選好轉場')
  await js(`sessionStorage.clear()`)   // 視窗關掉，這一次開著時暫時記的東西就沒了
  await open('#/videos/mix', '.montage-film', look)
  assert.deepEqual(await js(ORDER), ['雷茲三殺', '飛斯四殺'])
  await until(`${DECK} === 'montage-song' && document.querySelector('.montage-song > strong').textContent === '第一首'`, '歌還在')
  assert.deepEqual(await js(`${KEPT}.cuts`), ['open'])
})

test('歌打不開：說一聲，原本選的那首照放', async () => {
  reset(); view.give.songs = [...SONGS, { id: '壞掉.wav', name: '壞掉', version: '1' }]
  await enter(A, B)
  await click('.tune:nth-child(5)')
  await until(`document.querySelector('.film-wrong').textContent === '這首歌打不開，換一首試試'`, '說打不開')
  assert.equal(await js(DECK), 'montage-songs')
  await click('.tune:nth-child(3)')
  await until(`${DECK} === 'montage-song'`, '換一首就好了')
  assert.equal(await js(`document.querySelector('.film-wrong').textContent`), '')
  await click('.montage-acts .textlink')
  await until(`${DECK} === 'montage-songs'`, '換一首')
  await click('.tune:nth-child(5)')
  await until(`document.querySelector('.film-wrong').textContent.startsWith('這首歌打不開')`, '又打不開')
  assert.deepEqual(await js(`[${KEPT}.song, decodeURIComponent(document.querySelector('audio').src).includes('第一首')]`), ['第一首.wav', true])
})

test('從電腦選、LoL 官方免費歌：叫主程式去做；選的直接放，下載好的只加進清單；放不進來會說', async () => {
  reset()
  await enter(A, B)
  await click('.tune:nth-child(1)'); await click('.tune:nth-child(2)')
  assert.deepEqual((await sent()).map(m => m.type).filter(t => t.startsWith('song')), ['song', 'songsOnline'])
  assert.ok(await js(`document.querySelector('.tune:nth-child(2)').matches('.waiting')`))
  view.give.songs = [{ id: '下載的.wav', name: '下載的', version: '1' }, ...SONGS]
  await tell('songs', { added: '下載的.wav', chosen: false })
  await until(`document.querySelectorAll('.tune').length === 5`, '加進清單')
  assert.deepEqual(await js(`[${DECK}, document.querySelector('.tune.waiting'), document.querySelector('.round').ariaLabel]`), ['montage-songs', null, '播放'], '不會自己放起來')
  await tell('songs', { failed: '這首歌放不進來，換一首試試' })
  await until(`document.querySelector('.film-wrong').textContent === '這首歌放不進來，換一首試試'`, '說原因')
  view.give.songs = [{ id: '我選的.wav', name: '我選的', version: '1' }, ...view.give.songs]
  await tell('songs', { added: '我選的.wav', chosen: true })
  await until(`document.querySelector('.montage-song > strong').textContent === '我選的' && document.querySelector('.round').ariaLabel === '暫停'`, '選的直接放')
  assert.equal(await js(`document.querySelector('.film-wrong').textContent`), '')
})

test('匯出：照畫面上的順序、轉場、歌送出去；白線是進度；可以取消；沒做成會說原因；做好就去看', async () => {
  reset(); view.give['clips/join'] = {}; view.give['clips/unjoin'] = {}
  await enter(C, A, B)
  await pick(1, 2)
  await click('.cut-end .textlink')
  await until(`${DECK} === 'montage-songs'`, '收起來')
  await click('.tune:nth-child(3)')
  await until(`${DECK} === 'montage-song'`, '選好歌')
  await click('.film-acts .btn')
  await until(`document.querySelector('.montage-board').matches('.making')`, '開始')
  assert.deepEqual(await js('asked'), [['clips/join', { names: [C.id, A.id, B.id], cuts: ['focus', 'focus'], song: '第一首.wav', from: 0 }]])
  assert.equal(await js(`document.querySelector('.film-acts .btn').textContent`), '取消')
  const x = async part => { await tell('join', { part, done: null, failed: null }); await wait(300); return (await spot('.montage-head b', .5, 0)).x }
  const [a, b] = [await x(.2), await x(.6)]
  const board = await js(`(({ left, width }) => ({ left, width }))(document.querySelector('.montage-films').getBoundingClientRect())`)
  assert.ok(Math.abs((a - board.left) / board.width - .2) < .03 && Math.abs((b - board.left) / board.width - .6) < .03, '白線的位置就是進度')
  assert.deepEqual(await js(`[...document.querySelectorAll('.montage-join')].map(e => e.matches('.made'))`), [true, false])
  await press(' ', 32)
  assert.equal(await js(`document.querySelector('.round').ariaLabel`), '播放', '匯出中不能播')
  await click('.film-acts .btn')
  await tell('join', { part: null, done: null, failed: '' })
  await until(`!document.querySelector('.montage-board').matches('.making')`, '取消了')
  assert.deepEqual((await js('asked')).at(-1), ['clips/unjoin', {}])
  assert.deepEqual(await js(`[${DECK}, document.querySelector('.film-wrong').textContent, document.querySelectorAll('.made').length]`), ['montage-song', '', 0])

  view.give['clips/join'] = null
  await click('.film-acts .btn')
  await until(`!document.querySelector('.montage-board').matches('.making') && document.querySelector('.film-wrong').textContent`, '主程式不肯，說原因')
  view.give['clips/join'] = {}
  await click('.film-acts .btn')
  await until(`document.querySelector('.montage-board').matches('.making')`, '再來一次')
  await tell('join', { part: null, done: null, failed: '開始對局了，先停下來。打完再匯出一次。' })
  await until(`document.querySelector('.film-wrong').textContent.startsWith('開始對局了')`, '對局開始')
  await click('.film-acts .btn')
  view.give.clips = list(ALBUM, A, B, C, D)
  await tell('join', { part: null, done: ALBUM.id, failed: null })
  await until(`decodeURIComponent(location.hash) === '#/videos/${ALBUM.id}' && document.querySelector('.film-name .streak')`, '去看做好的')
  assert.equal(await js(`document.querySelector('.film-name').textContent`), '合輯3 段')
  assert.equal(await js(`document.querySelector('.back').textContent`), '返回接成一支')
})

test('匯出到一半去別頁，回來進度還在；別人的進度不會算到這一支', async () => {
  reset(); view.give['clips/join'] = {}
  await enter(A, B)
  await click('.film-acts .btn')
  await until(`document.querySelector('.montage-board').matches('.making')`, '開始')
  view.give.clips = { ...list(A, B, C, D), joining: .5 }
  await click('#nav a[href="#/videos"]')
  await until(`location.hash === '#/videos' && !!document.querySelector('.clip')`, '去影片頁')
  await js(`history.back()`)
  await until(`document.querySelector('.montage-board')?.matches('.making')`, '回來還在做')
  assert.equal(await js(`document.querySelector('.film-acts .btn').textContent`), '取消')
  await tell('join', { failed: '' })
  await until(`!document.querySelector('.montage-board').matches('.making')`, '停了')
  await enter(C, D)
  assert.equal(await js(`document.querySelector('.montage-board').matches('.making')`), false)
  await tell('join', { part: .7 })
  assert.equal(await js(`document.querySelector('.montage-board').matches('.making')`), false)
})

test('合輯：自己一排，四個頭像、封面切成幾條，點開照看', async () => {
  reset(); view.give.clips = list(ALBUM, A, B)
  await open('#/videos', '.clip')
  assert.equal(await js(`document.querySelector('.clip-game-name').textContent`), '合輯22:05')
  assert.deepEqual(await js(`[document.querySelectorAll('.clip-game .faces img').length, document.querySelectorAll('${card(ALBUM)} .clip-seams i').length, document.querySelectorAll('.clip-seams').length]`), [3, 2, 1])
  assert.ok(await js(`document.querySelector('${card(ALBUM)}').matches('.grand')`))
  assert.deepEqual(await js(`[...document.querySelectorAll('.clip-game-name')].slice(1).map(e => e.textContent)`), ['飛斯21:00', '雷茲20:00'], '寫的是那場幾點開始')
})

test('有的只有橫式就不給切直式；挑的都不見了就叫他回去挑', async () => {
  reset(); view.give.clips = list(A, { ...B, tall: false }); view.give.songs = []
  await enter(A, B)
  assert.equal(await js(`!!document.querySelector('.film-bar .seg')`), false)
  reset(); view.give.clips = list(A, B, C, D)
  await enter(A, B)
  await click('.film-bar .seg label:last-of-type')
  await until(`document.querySelector('.screen').matches('.tall') && document.querySelector('.screen-film').width < document.querySelector('.screen-film').height`, '換成直式')
  view.give.clips = list(C)
  await open('#/videos/mix', '.page.empty')
  assert.equal(await js(`document.querySelector('h1').textContent`), '還沒有挑片段')
})

test('系統關掉動畫：挑轉場、播放、匯出都照常', async () => {
  reset(); view.give['clips/join'] = {}
  await calm(true)
  try {
    look = { motion: 'on' }
    await enter(A, B)
    await pick(1, 3)
    assert.deepEqual(await js(JOINS), ['柔光'])
    assert.equal(await js(`document.querySelector('.round').ariaLabel`), '播放', '不會自己播')
    await click('.cut-end .textlink'); await click('.film-acts .btn')
    view.give.clips = list(ALBUM, A, B)
    await tell('join', { done: ALBUM.id })
    await until(`decodeURIComponent(location.hash) === '#/videos/${ALBUM.id}'`, '去看做好的')
  } finally { look = {}; await calm(false) }
})

const roomy = async () => {
  const bad = []
  try { for (const width of WIDTHS) { await size(width); await wait(120); for (const b of await squeezed()) bad.push(`${width} 寬：${b}`) } } finally { await size(1190); await until('innerWidth === 1190', '視窗回到原本的寬') }
  assert.deepEqual(bad, [])
}
test('每一種寬度都不會擠破', async () => {
  reset()
  await enter(A, B, C, D)
  await click('.tune:nth-child(3)')
  await until(`${DECK} === 'montage-song'`, '選好歌')
  await roomy()
  await click('.montage-join')
  await until(`${DECK} === 'montage-cuts'`, '挑轉場')
  await roomy()
})

test('整輪下來頁面沒有出錯', () => assert.deepEqual(errors, []))
