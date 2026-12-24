// 接成一支：上面看成品，中間排順序和挑轉場，下面放歌。匯出之後就是影片頁裡的一支
import { sideways } from '../ui/sideways.js'
import { h } from '../core/dom.js'
import { back, backLabel, go } from '../core/router.js'
import { api } from '../core/data.js'
import { hear, send } from '../core/host.js'
import { clock } from '../core/format.js'
import { play, still, reach, EASE, SPRING, SWEEP } from '../core/motion.js'
import { segmented, toggle } from '../ui/controls.js'
import { load, post, file, pathOf, streak, face, icon, morphTo, draft, keep, fly, flying, alight } from '../ui/clips.js'
import { CUTS, cutOf, mixer } from '../ui/mixer.js'

const CELL = 112 / 136       // 小圖一格的寬高比
const GAME = .4              // 有音樂的時候，遊戲的聲音留多少
const NEAR = .8              // 挑轉場時，從前面幾秒放到後面幾秒
const LAST = 1.8             // 音樂在最後幾秒慢慢收掉
const BEATS = 20             // 音樂的波形一秒取幾點
const ROLL = 860             // 進場時那條白線從左掃到右要多久（毫秒）

export default async function mix() {
  const saved = draft(), flown = flying()
  const [data, found] = await Promise.all([load(), api('songs').catch(() => [])])
  let list = saved.clips.map(id => data.clips.find(c => c.id === id)).filter(Boolean)
  if (!list.length) return { el: h('section', { class: 'page empty' }, h('h1', null, '還沒有挑片段'), h('button', { class: 'btn', type: 'button', onClick: () => go('/videos') }, '去影片頁挑')) }
  const nameOf = clip => `${data.hero(clip.champion)?.name ?? clip.name}${clip.label}`
  let cuts = list.slice(1).map((_, i) => cutOf(saved.cuts?.[i] ?? saved.cuts?.at(-1)).id)
  let songs = found, song = null, kept = found.find(s => s.id === saved.song) ?? null, from = saved.from ?? 0   // kept：上次選的那首，還沒載入好
  let now = 0, turn = 0, going = false, until = null, making = false
  let tall = !list.every(c => c.wide)

  // ── 每一段在整支裡的位置。轉場的時候，前一段的結尾和後一段的開頭是疊在一起的 ──
  let parts = [], total = 0
  function lay() {
    let t = 0
    parts = list.map((clip, i) => {
      const out = i < cuts.length ? Math.min(cutOf(cuts[i]).long, clip.length / 2, list[i + 1].length / 2) : 0
      const part = { clip, from: t, to: t + clip.length, out }
      t = part.to - out
      return part
    })
    total = parts.at(-1).to
    note()
  }
  const tuned = () => (song ?? kept)?.id ?? null
  const note = () => keep({ clips: list.map(c => c.id), cuts, song: tuned(), from, making })
  const at = t => Math.max(0, parts.findLastIndex(p => t >= p.from))

  // ── 畫面。所有片段都畫在同一張畫布上，轉場才混得起來。只開著現在這一支和前後各一支 ──
  const screen = mixer(h('canvas', { class: 'screen-film', width: 1280, height: 720 }))
  const glow = h('canvas', { class: 'screen-glow', width: 32, height: 18, 'aria-hidden': 'true' }), light = glow.getContext('2d')
  const beat = h('span', { class: 'screen-beat', 'aria-hidden': 'true' }, icon.play())
  const stage = h('div', { class: 'screen', tabindex: '-1', onClick: () => tap() }, glow, h('i', { class: 'screen-dim' }), screen.canvas, beat)
  const shelf = h('div', { class: 'montage-shelf', 'aria-hidden': 'true' }), films = new Map()
  const unload = v => { v.pause(); v.remove(); v.removeAttribute('src'); v.load() }
  function film(i) {
    const { clip } = parts[i]
    if (films.has(clip)) return films.get(clip)
    const v = h('video', { playsInline: true, preload: 'auto', src: file(clip, tall ? 'tall' : 'wide') })
    // 拖的時候只追最新的位置：上一次還沒跳到，就先記著
    v.addEventListener('seeked', () => { if (v.wish === undefined) { if (!going) paint() } else { v.currentTime = v.wish; delete v.wish } })
    v.addEventListener('loadeddata', () => { if (!going) paint() })
    v.addEventListener('error', () => { if (v.hasAttribute('src')) tell({ message: `${nameOf(clip)}那段打不開` }) })
    films.set(clip, v); shelf.append(v)
    return v
  }
  function ready(i) {
    for (const [clip, v] of films) if (![i - 1, i, i + 1].some(n => parts[n]?.clip === clip)) { films.delete(clip); unload(v) }
    film(i)
    if (parts[i + 1]) film(i + 1)
  }
  const overlap = i => i > 0 && now < parts[i - 1].to   // 這一段開頭還和前一段疊著
  function paint() {
    if (swapping) return   // 新的還沒好，先留著原本的畫面
    const i = at(now), b = film(i), a = overlap(i) ? film(i - 1) : null, seen = v => v?.readyState >= 2
    if (!seen(b) && !seen(a)) return
    const one = seen(b) ? b : a, size = Math.min(1, stage.offsetHeight * devicePixelRatio / one.videoHeight || 1)
    screen.size(Math.round(one.videoWidth * size), Math.round(one.videoHeight * size))
    if (seen(a) && seen(b)) { screen.put(0, a); screen.put(1, b); screen.draw(cuts[i - 1], (now - parts[i].from) / parts[i - 1].out) }
    else { screen.put(0, one); screen.draw() }
    if (going && still()) return
    light.globalAlpha = going ? .07 : 1   // 後面那片光一次只混一點點進去，團戰時才不會一閃一閃
    light.drawImage(screen.canvas, 0, 0, 32, 18)
  }

  // ── 播放：跟著現在這一支的時間走，快到下一段就先讓它跑起來 ──
  const tune = h('audio', { preload: 'auto', loop: true })
  const aim = (v, t) => { if (v.seeking) v.wish = t; else if (Math.abs(v.currentTime - t) > .004) v.currentTime = t }
  const run = v => v.play().catch(() => {})
  function seek(t) {
    until = null
    now = Math.min(total, Math.max(0, t))
    turn = at(now)
    ready(turn)
    aim(film(turn), now - parts[turn].from)
    if (overlap(turn)) aim(film(turn - 1), now - parts[turn - 1].from)
    if (parts[turn + 1]) aim(film(turn + 1), 0)   // 下一段看過的話還停在中間，先回到開頭等著
    if (going) for (const [clip, v] of films) clip === parts[turn].clip || overlap(turn) && clip === parts[turn - 1].clip ? run(v) : v.pause()
    if (song) tune.currentTime = (from + now) % song.length
    paint(); move()
  }
  function start() {
    if (now >= total - .05) seek(0)
    going = true
    run(film(turn))
    if (overlap(turn)) run(film(turn - 1))
    if (song) { tune.currentTime = (from + now) % song.length; run(tune) }
    playing(); loud()
    requestAnimationFrame(tick)
  }
  function stop() {
    going = false; until = null
    for (const v of films.values()) v.pause()
    tune.pause()
    playing(); paint(); move()
  }
  const flip = () => { const was = going; if (was) stop(); until = null; if (!was) start() }
  function tick() {
    if (!going || !stage.isConnected) return
    const lead = film(turn)
    if (!lead.seeking && !lead.paused) now = Math.max(now, parts[turn].from + lead.currentTime)
    if (lead.ended) now = parts[turn].to
    if (parts[turn + 1] && now >= parts[turn + 1].from) { turn++; ready(turn); run(film(turn)) }
    else if (turn && !overlap(turn)) film(turn - 1).pause()
    if (now >= (until ?? total) - .01) { now = Math.min(now, total); return stop() }
    if (song) follow()
    loud(); paint(); move()
    requestAnimationFrame(tick)
  }
  // 每次換到下一段，畫面都會慢個幾十毫秒。歌跟著放慢一點點，接很多段也不會越差越多
  function follow() {
    if (tune.seeking || tune.paused) return
    const right = (from + now) % song.length, early = tune.currentTime - right
    if (Math.abs(early) > 1) { tune.playbackRate = 1; tune.currentTime = right }
    else tune.playbackRate = Math.abs(early) < .015 ? 1 : 1 - Math.min(.03, Math.max(-.03, early))
  }
  // 點畫面或按空白鍵：畫面中間閃一下現在變成播放還是暫停
  function tap() {
    if (making) return
    flip()
    morphTo(beat.firstChild, !going)
    play(beat, [{ opacity: 0, transform: 'scale(.62)' }, { opacity: 1, transform: 'scale(1)', offset: .22 }, { opacity: 0, transform: 'scale(1.34)' }], 640)
  }

  // ── 播放列 ──
  const button = (label, picture, onClick, plain) => h('button', { class: 'round' + (plain ? ' plain-icon' : ''), type: 'button', 'aria-label': label, onClick }, picture)
  const go1 = button('播放', icon.play(), flip)
  const playing = () => { morphTo(go1.firstChild, going); go1.setAttribute('aria-label', going ? '暫停' : '播放') }
  let volume = Math.min(1, Math.max(0, Number(localStorage.getItem('volume') ?? 1) || 0)), muted = false   // 和播放頁共用同一個音量
  const level = h('input', { class: 'volume', type: 'range', min: '0', max: '1', step: '.05', 'aria-label': '音量' })
  const mute = button('靜音', icon.loud(), () => { muted = !muted; if (!muted && !volume) volume = .5; loud() }, true)
  level.addEventListener('input', () => { muted = false; volume = Number(level.value); localStorage.setItem('volume', volume); loud() })
  let gain = 1   // 每首歌的音量不一樣，調到差不多大聲
  function loud() {
    const off = muted || !volume, all = off ? 0 : volume, game = all * (song ? GAME : 1)
    const k = overlap(turn) ? Math.min(1, Math.max(0, (now - parts[turn].from) / parts[turn - 1].out)) : 1
    film(turn).volume = game * Math.sin(k * Math.PI / 2)
    if (k < 1) film(turn - 1).volume = game * Math.cos(k * Math.PI / 2)
    tune.volume = Math.min(1, all * gain * Math.min(1, Math.max(0, (total - now) / LAST)))
    if (mute.getAttribute('aria-pressed') !== String(off)) { mute.replaceChildren(off ? icon.mute() : icon.loud()); mute.setAttribute('aria-pressed', String(off)) }
    level.value = off ? 0 : volume; level.style.setProperty('--v', level.value)
  }
  const time = h('span', { class: 'num film-time' })
  const wrong = h('span', { class: 'film-wrong', role: 'status' }), tell = e => { wrong.textContent = e?.message ?? '' }
  const shape = list.every(c => c.wide && c.tall) && segmented({ label: '橫式或直式', value: 'wide', options: [{ value: 'wide', label: '橫式' }, { value: 'tall', label: '直式' }], onChange: v => reshape(v === 'tall') })
  const controls = h('div', { class: 'film-bar' }, go1, h('span', { class: 'sound' }, mute, level), time, h('span', { class: 'grow' }), wrong, shape)
  controls.addEventListener('click', e => { if (e.detail && !e.target.closest('.seg')) stage.focus({ preventScroll: true }) })
  // 換橫式、直式：現在這個畫面先留著，新的好了再淡過去
  let swapping = null
  function reshape(on) {
    if (on === tall) return
    swapping?.()
    const was = going, old = h('canvas', { class: 'screen-shot', width: screen.canvas.width, height: screen.canvas.height })
    old.getContext('2d').drawImage(screen.canvas, 0, 0)
    if (was) stop()
    tall = on
    for (const v of films.values()) unload(v)
    films.clear()
    const next = film(at(now)), end = swapping = () => { for (const e of ['seeked', 'loadeddata']) next.removeEventListener(e, done); swapping = null }
    const done = () => {
      if (next.readyState < 2 || next.seeking || next.wish !== undefined) return
      end()
      stage.classList.toggle('tall', on)
      if (!still()) {
        screen.canvas.after(old)
        const gone = old.animate([{ opacity: 1 }, { opacity: 0 }], { duration: 360, easing: EASE, fill: 'forwards' })
        gone.finished.then(() => old.remove(), () => old.remove())
        play(screen.canvas, [{ transform: 'scale(1.03)' }, { transform: 'none' }], 620)
      }
      paint()
      if (was && !going) start()
    }
    for (const e of ['seeked', 'loadeddata']) next.addEventListener(e, done)
    seek(now)
  }

  // ── 中間那一排：片段照順序排，中間的圓鈕是轉場 ──
  const row = h('div', { class: 'montage-films' }), line = h('i', { class: 'reel-head montage-head' }, h('b')), sweep = h('i', { class: 'reel-sweep montage-sweep' })
  const boxes = new Map(), knots = []
  function boxOf(clip) {
    if (boxes.has(clip)) return boxes.get(clip)
    const strip = h('div', { class: 'montage-strip' }), sheet = new Image()
    const box = h('article', { class: 'montage-film', tabindex: '0', 'aria-label': nameOf(clip), style: { '--n': clip.length } }, strip, face(clip, data, 30), streak(clip), h('span', { class: 'num' }, clock(clip.length)),
      h('button', { class: 'montage-off', type: 'button', 'aria-label': `拿掉${nameOf(clip)}`, onClick: () => take(clip) }, icon.cross()))
    // 照這一格多寬決定放幾張小圖，才不會被拉扁
    box.fit = () => {
      if (!sheet.naturalWidth) return
      const have = Math.round(sheet.naturalWidth / 112), want = Math.max(1, Math.round(strip.offsetWidth / (strip.offsetHeight * CELL)))
      if (strip.childElementCount !== want) strip.replaceChildren(...Array.from({ length: want }, (_, i) => h('i', { style: {
        'background-image': `url("${sheet.src}")`, 'background-size': `${have * 100}% 100%`, 'background-position': `${have > 1 ? Math.floor((i + .5) / want * have) / (have - 1) * 100 : 0}% 0` } })))
    }
    sheet.onload = box.fit
    sheet.src = file(clip, 'strip')
    boxes.set(clip, box)
    return box
  }
  const knotOf = i => knots[i] ??= h('button', { class: 'montage-join', type: 'button', 'aria-expanded': 'false', onClick: () => choose(i) }, h('span', null, icon.join()))
  function fill() {
    row.replaceChildren(...list.flatMap((clip, i) => i ? [knotOf(i - 1), boxOf(clip)] : [boxOf(clip)]))
    row.classList.toggle('one', list.length === 1)
    out.disabled = list.length < 2   // 只剩一段就沒東西可以接
    cuts.forEach((id, i) => { knotOf(i).setAttribute('aria-label', `${nameOf(list[i])}和${nameOf(list[i + 1])}中間的轉場：${cutOf(id).name}`); knotOf(i).title = cutOf(id).name })
    arrange()
  }
  // 白線在哪：片段中間有縫，轉場的時候就從前一段的尾巴走到後一段的開頭
  let spots = []
  function arrange() {
    spots = list.map(c => ({ left: boxOf(c).offsetLeft, width: boxOf(c).offsetWidth }))
    for (const c of list) boxOf(c).fit()
    move()
  }
  const inside = (i, t) => spots[i].left + spots[i].width * Math.min(1, (t - parts[i].from) / parts[i].clip.length)
  function spot(t) {
    const i = at(t)
    if (!i || t >= parts[i - 1].to) return inside(i, t)
    const k = (t - parts[i].from) / parts[i - 1].out
    return inside(i - 1, parts[i].from) * (1 - k) + inside(i, parts[i - 1].to) * k
  }
  function move() {
    if (making || !spots.length) return
    board.style.setProperty('--x', `${spot(now)}px`)
    const text = `${clock(now > total - .05 ? Math.round(total) : Math.floor(now + .01))}|${clock(Math.round(total))}`
    if (time.dataset.text !== text) { time.dataset.text = text; const [a, b] = text.split('|'); time.replaceChildren(h('b', null, a), ` / ${b}`) }
  }
  // 換順序或拿掉一段之後，畫面還是停在同一個地方
  function rebuild(change) {
    const { clip, from: begun } = parts[turn], inner = now - begun
    change()
    lay(); if (song) slip(from)
    fill()
    const i = list.indexOf(clip)
    seek(i < 0 ? Math.min(now, total) : parts[i].from + inner)
  }
  function take(clip) {
    const box = boxOf(clip), left = list.filter(c => !boxOf(c).classList.contains('gone')), beside = knots[Math.min(list.indexOf(clip), cuts.length - 1)]
    if (left.length < 2 || !left.includes(clip)) return
    choose(-1)
    box.classList.add('gone')
    const done = () => rebuild(() => { const i = list.indexOf(clip); boxes.delete(clip); list.splice(i, 1); cuts.splice(Math.min(i, cuts.length - 1), 1) })
    if (still()) return done()
    // 這一格收起來，旁邊的跟著補過來
    beside.animate([{ width: '12px', opacity: 1 }, { width: 0, opacity: 0 }], { duration: 380, easing: EASE, fill: 'forwards' }).finished.then(a => a.cancel())
    box.animate([{ flexGrow: clip.length, minWidth: 0, opacity: 1 }, { flexGrow: .001, minWidth: 0, opacity: 0 }], { duration: 380, easing: EASE, fill: 'forwards' }).finished.then(done)
  }
  // 按一下是跳到那裡，拖著是換順序
  row.addEventListener('pointerdown', e => {
    const box = e.target.closest('.montage-film'), clip = list.find(c => boxes.get(c) === box)
    if (!clip || e.button || making || e.target.closest('button')) return
    e.preventDefault(); box.focus({ preventScroll: true })
    const edge = row.getBoundingClientRect().left, grab = e.clientX - edge - box.offsetLeft
    let moved = false
    const place = x => { box.style.translate = `${x - edge - grab - box.offsetLeft}px 0` }
    const slide = m => {
      if (!moved && Math.abs(m.clientX - e.clientX) < 6) return
      if (!moved) { moved = true; choose(-1); if (going) stop(); box.classList.add('held') }
      place(m.clientX)
      const middle = m.clientX - edge - grab + box.offsetWidth / 2, i = list.indexOf(clip)
      const to = list.reduce((n, c) => n + (c !== clip && boxOf(c).offsetLeft + boxOf(c).offsetWidth / 2 < middle ? 1 : 0), 0)
      if (to === i) return
      const was = new Map([...row.children].map(x => [x, x.offsetLeft]))
      rebuild(() => { list = list.filter(c => c !== clip); list.splice(to, 0, clip) })
      for (const x of row.children) if (x !== box && was.has(x) && was.get(x) !== x.offsetLeft) play(x, [{ transform: `translateX(${was.get(x) - x.offsetLeft}px)` }, { transform: 'none' }], 360)
      place(m.clientX)
    }
    const drop = m => {
      row.removeEventListener('pointermove', slide)
      if (moved) {
        const off = box.style.translate
        box.style.translate = ''; box.classList.remove('held')
        play(box, [{ translate: off, scale: '1.04' }, { translate: '0 0', scale: '1' }], 420)
        seek(parts[list.indexOf(clip)].from); box.focus({ preventScroll: true })
      } else if (m.type === 'pointerup') { const i = list.indexOf(clip); seek(parts[i].from + (e.clientX - edge - spots[i].left) / spots[i].width * clip.length) }
    }
    row.setPointerCapture?.(e.pointerId)
    row.addEventListener('pointermove', slide)
    row.addEventListener('pointerup', drop, { once: true }); row.addEventListener('pointercancel', drop, { once: true })
  })
  row.addEventListener('keydown', e => {   // 鍵盤：Shift 加左右是換順序，Delete 是拿掉
    const clip = list.find(c => boxes.get(c) === e.target), way = e.shiftKey && { ArrowLeft: -1, ArrowRight: 1 }[e.key]
    if (!clip || making) return
    if (e.key === 'Delete') { e.preventDefault(); return take(clip) }
    const to = list.indexOf(clip) + way
    if (!way || !list[to]) return
    e.preventDefault(); e.stopPropagation()
    rebuild(() => { list = list.filter(c => c !== clip); list.splice(to, 0, clip) })
    boxes.get(clip).focus({ preventScroll: true })
  })
  // 抓著白線上面那個點可以拖
  line.firstChild.addEventListener('pointerdown', e => {
    if (e.button || making) return
    e.preventDefault(); e.stopPropagation()
    const was = going, edge = row.getBoundingClientRect().left
    if (was) stop()
    const slide = m => {
      const x = m.clientX - edge, i = Math.max(0, spots.findLastIndex(s => x >= s.left))
      seek(parts[i].from + Math.min(1, Math.max(0, (x - spots[i].left) / spots[i].width)) * parts[i].clip.length)
    }
    line.classList.add('held')
    line.firstChild.setPointerCapture?.(e.pointerId)
    line.firstChild.addEventListener('pointermove', slide)
    line.firstChild.addEventListener('lostpointercapture', () => { line.firstChild.removeEventListener('pointermove', slide); line.classList.remove('held'); if (was) start() }, { once: true })
  })

  // ── 下面那一排輪流放三種東西：挑歌、歌的波形、挑轉場 ──
  const panels = { songs: h('div', { class: 'montage-songs' }), song: h('div', { class: 'montage-song' }), cuts: h('div', { class: 'montage-cuts' }) }
  const deck = h('div', { class: 'montage-deck' }, Object.values(panels))
  const usual = () => song ? 'song' : 'songs'
  for (const p of Object.values(panels)) p.inert = true
  function show(name, origin = 0) {
    board.dataset.deck = name
    for (const [key, panel] of Object.entries(panels)) {
      if (panel.inert === (key !== name)) continue
      panel.inert = key !== name
      if (panel.inert) continue
      // 從點的那個地方往兩邊一格一格浮上來
      const width = deck.offsetWidth || 1
      ;[...panel.children].forEach(x => play(x, [{ opacity: 0, transform: 'translateY(18px) scale(.95)' }, { opacity: 1, transform: 'none' }], 520, 40 + Math.abs(x.offsetLeft + x.offsetWidth / 2 - origin) / width * 260))
    }
  }

  // ── 挑轉場：每一格都用這兩段自己的畫面，一直示範給你看。選了就在上面放一次 ──
  let open = -1, since = 0, showing = 0
  const small = mixer(), pictures = new Map()
  small.size(320, 180)
  const tiles = CUTS.map(cut => h('button', { class: 'cut', type: 'button', role: 'radio', 'aria-checked': 'false', onClick: () => pick(cut.id) }, h('canvas', { width: 320, height: 180, 'aria-hidden': 'true' }), h('span', null, cut.name)))
  const every = toggle({ label: '每一段都用這個', value: true, onChange: on => { if (on && open >= 0) pick(cuts[open]) } })
  const all = h('label', { class: 'cut-all' }, '每一段都用', every)
  const choices = h('div', { class: 'cut-tiles', role: 'radiogroup', 'aria-label': '轉場' }, tiles)
  sideways(choices)
  panels.cuts.append(choices, h('div', { class: 'cut-end' }, all, h('button', { class: 'textlink', type: 'button', onClick: () => choose(-1) }, '好了')))
  function picture(clip) {
    if (!pictures.has(clip)) { const p = new Image(); p.src = file(clip, 'poster'); pictures.set(clip, p.decode().then(() => p, () => h('canvas', { width: 320, height: 180 }))) }
    return pictures.get(clip)
  }
  async function choose(i) {
    if (making) return
    open = i === open ? -1 : i
    knots.forEach((k, n) => { k.classList.toggle('open', n === open); k.setAttribute('aria-expanded', String(n === open)) })
    if (open < 0) return show(usual(), spots.length ? line.offsetLeft : 0)
    const mine = open, [a, b] = await Promise.all([picture(list[i]), picture(list[i + 1])])
    if (open !== mine) return
    every.set(new Set(cuts).size === 1); all.hidden = cuts.length < 2
    small.put(0, a); small.put(1, b)
    since = performance.now()
    cancelAnimationFrame(showing); mark(); demo(since)
    show('cuts', knots[i].offsetLeft)
  }
  const mark = () => tiles.forEach((t, i) => t.setAttribute('aria-checked', String(CUTS[i].id === cuts[open])))
  function demo(t) {
    if (open < 0) return
    tiles.forEach((tile, i) => {
      const { id, long } = CUTS[i], half = 1.9, s = Math.max(0, (t - since) / 1000 - i * .11) % (half * 2), swap = s >= half   // 換過去、停一下、再換回來
      let k = Math.min(1, Math.max(0, (s % half - (half - Math.max(long, .01))) / Math.max(long, .01)))
      if (still()) k = .4
      id === 'none' ? small.draw(null, 0, still() || swap !== k >= .5) : small.draw(id, k, swap)
      tile.firstChild.getContext('2d').drawImage(small.canvas, 0, 0)
    })
    if (!still()) showing = requestAnimationFrame(demo)
  }
  function pick(id) {
    cuts = cuts.map((old, i) => every.firstChild.checked || i === open ? id : old)
    const i = open
    lay(); if (song) slip(from)
    fill(); mark()
    if (still()) return seek(Math.min(now, total))
    if (going) stop()
    seek(Math.max(0, parts[i + 1].from - NEAR))
    until = Math.min(total, parts[i].to + NEAR)
    start()
    const knot = knots[i].firstChild
    play(knot, [{ scale: 1.5 }, { scale: 1 }], 760, 0, SPRING)
  }

  // ── 音樂 ──
  const url = s => `/api/songs/${encodeURIComponent(s.id)}?v=${s.version}`
  const title = h('strong'), waves = [0, 1].map(() => h('canvas', { class: 'montage-wave', 'aria-hidden': 'true' }))
  const slider = h('div', { class: 'montage-tune', tabindex: '0', role: 'slider', 'aria-label': '從歌的哪裡開始', 'aria-valuemin': '0' }, waves)
  panels.song.append(slider, title, h('div', { class: 'montage-acts' }, h('button', { class: 'textlink', type: 'button', onClick: () => show('songs') }, '換一首'), h('button', { class: 'textlink', type: 'button', onClick: () => use(null) }, '不要音樂')))
  const tile = (label, more, onClick, cls = '') => h('button', { class: `tune ${cls}`, type: 'button', onClick }, h('strong', null, label), more)
  const lengths = new Map(), near = new IntersectionObserver(all => { for (const { target, isIntersecting } of all) if (isIntersecting) { near.unobserve(target); target.measure() } }, { root: panels.songs, rootMargin: '0px 300px' })
  const sides = sideways(panels.songs)
  function offer(added) {
    const online = tile('LoL 官方免費歌', icon.out(), () => { send('songsOnline'); online.classList.add('waiting') }, 'more')
    panels.songs.replaceChildren(tile('從電腦選', icon.plus(), () => send('song'), 'more'), online, ...songs.map(s => {
      const key = url(s), length = h('span', { class: 'num' }, lengths.get(key) ?? ''), one = tile(s.name, length, () => use(s, true), s.id === song?.id ? 'on' : '')
      one.measure = () => {
        const probe = new Audio()
        probe.preload = 'metadata'
        probe.onloadedmetadata = () => { lengths.set(key, clock(Math.round(probe.duration))); length.textContent = lengths.get(key); probe.removeAttribute('src') }
        probe.src = key
      }
      if (!lengths.has(key)) near.observe(one)
      if (s.id === added) requestAnimationFrame(() => { one.scrollIntoView({ inline: 'nearest', block: 'nearest' }); play(one, [{ opacity: 0, scale: .8 }, { opacity: 1, scale: 1 }], 760, 0, SPRING) })
      return one
    }))
    sides()
  }
  let peaks = null
  async function use(next, listen) {
    if (next && next.id === song?.id && next.version === song.version) return show('song')
    const was = going
    if (was) stop()
    if (!next) {
      song = kept = peaks = null; from = 0
      tune.removeAttribute('src'); tune.load()
      lay(); offer(); show('songs'); loud()
      return
    }
    tune.src = url(next)
    const length = await new Promise(done => { tune.onloadedmetadata = () => done(tune.duration); tune.onerror = () => done(0) })
    kept = null
    if (!length) {   // 原本有選的就接著用原本的
      tell({ message: '這首歌打不開，換一首試試' })
      if (song) tune.src = url(song); else { from = 0; tune.removeAttribute('src'); tune.load(); note(); show('songs') }
      return
    }
    tell()
    if (listen) from = 0
    song = { ...next, length }; peaks = null; gain = 1
    slip(from)
    title.textContent = next.name
    offer(); show('song'); loud()
    if (listen && !making) { seek(0); start() }
    try {
      const bytes = await (await fetch(url(next))).arrayBuffer(), sound = await new OfflineAudioContext(1, 1, 8000).decodeAudioData(bytes)
      if (song?.id !== next.id) return
      const raw = sound.getChannelData(0), step = Math.floor(sound.sampleRate / BEATS)
      peaks = Float32Array.from({ length: Math.floor(raw.length / step) }, (_, i) => { let sum = 0; for (let j = i * step; j < (i + 1) * step; j++) sum += raw[j] * raw[j]; return Math.sqrt(sum / step) })
      const rms = Math.sqrt(peaks.reduce((n, p) => n + p * p, 0) / peaks.length) || 1
      gain = Math.min(2.5, .17 / rms)   // 大約 -15 LUFS，和匯出的差不多
      wave(); loud()
      play(slider, [{ clipPath: 'inset(0 100% 0 0)' }, { clipPath: 'inset(0 0 0 0)' }], 900, 0, SWEEP)
    } catch { /* 解不開就沒有波形，還是能放 */ }
  }
  // 從歌的第幾秒開始
  function slip(t) {
    from = Math.min(Math.max(0, song.length - total), Math.max(0, t))
    slider.setAttribute('aria-valuemax', String(Math.round(Math.max(0, song.length - total)))); slider.setAttribute('aria-valuenow', String(Math.round(from))); slider.setAttribute('aria-valuetext', `從 ${clock(Math.round(from))} 開始`)
    lay(); wave()
  }
  function wave() {
    const wide = slider.offsetWidth, high = slider.offsetHeight, n = Math.floor(wide / 5), top = peaks?.reduce((a, b) => Math.max(a, b), 0) || 1
    if (!wide) return
    for (const c of waves) {
      Object.assign(c, { width: wide * devicePixelRatio, height: high * devicePixelRatio })
      const pen = c.getContext('2d')
      pen.scale(devicePixelRatio, devicePixelRatio)
      pen.fillStyle = getComputedStyle(c).color
      for (let i = 0; i < n; i++) {
        const a = Math.floor((from + i / n * total) * BEATS), b = Math.max(a + 1, Math.floor((from + (i + 1) / n * total) * BEATS))
        let loudest = 0
        for (let j = a; j < b; j++) loudest = Math.max(loudest, peaks?.[j % peaks.length] ?? 0)
        const tall = Math.max(3, (loudest / top) ** .8 * (high - 4))
        pen.beginPath(); pen.roundRect(i * 5 + 1, (high - tall) / 2, 3, tall, 1.5); pen.fill()
      }
    }
  }
  slider.addEventListener('pointerdown', e => {
    if (e.button || making || song.length <= total) return
    e.preventDefault(); slider.focus({ preventScroll: true })
    const begun = from, slide = m => slip(begun - (m.clientX - e.clientX) / slider.offsetWidth * total)
    slider.setPointerCapture?.(e.pointerId); slider.classList.add('held')
    slider.addEventListener('pointermove', slide)
    slider.addEventListener('lostpointercapture', () => { slider.removeEventListener('pointermove', slide); slider.classList.remove('held'); if (going) tune.currentTime = (from + now) % song.length }, { once: true })
  })
  slider.addEventListener('wheel', e => { if (making || song.length <= total) return; e.preventDefault(); slip(from + Math.sign(e.deltaY || e.deltaX) * 1.5); if (going) tune.currentTime = (from + now) % song.length }, { passive: false })
  slider.addEventListener('keydown', e => { const way = { ArrowLeft: -1, ArrowRight: 1 }[e.key]; if (!way || making) return; e.preventDefault(); e.stopPropagation(); slip(from + way) })

  // ── 匯出：白線從頭走到尾就是進度，走過的地方亮起來；到底的時候所有的縫一次合起來 ──
  const out = h('button', { class: 'btn', type: 'button', onClick: () => making ? post('unjoin', {}).catch(() => {}) : join() }, '匯出')
  function busy(on) {
    making = on; note()
    board.classList.toggle('making', on); board.inert = on; controls.inert = on
    out.textContent = on ? '取消' : '匯出'
    if (!on) move()
  }
  function progress(part) {
    const x = spot(Math.min(1, part) * total)
    board.style.setProperty('--x', `${x}px`)
    knots.slice(0, cuts.length).forEach(k => {
      if (k.classList.contains('made') || k.offsetLeft + 6 > x) return
      k.classList.add('made')
      play(k.firstChild, [{ scale: 1.6, opacity: 1 }, { scale: .3, opacity: 0 }], 520)
    })
  }
  async function join() {
    if (going) stop()
    choose(-1); tell()
    busy(true); progress(0)
    try { await post('join', { names: list.map(c => c.id), cuts, song: tuned(), from }) } catch (e) { reopen(); tell(e) }
  }
  function reopen() { busy(false); for (const k of knots) k.classList.remove('made'); show(usual()) }
  async function finished(id) {
    if (!going) progress(1)
    const was = [...row.children].map(x => x.getBoundingClientRect())
    row.classList.add('whole')
    if (!still()) {
      ;[...row.children].forEach((x, i) => { const r = x.getBoundingClientRect(); if (r.width) x.animate([{ transform: `translateX(${was[i].left - r.left}px)` }, { transform: 'none' }], { duration: 460, easing: EASE }) })
      play(row, [{ filter: 'brightness(1)' }, { filter: 'brightness(1.9)', offset: .5 }, { filter: 'brightness(1)' }], 720)
      await new Promise(done => setTimeout(done, 640))
    }
    busy(false)
    if (el.isConnected) go(pathOf({ id }))
  }

  const head = h('header', { class: 'film-head' }, h('button', { class: 'btn quiet back', type: 'button', onClick: () => { fly(list.map(c => [c.id, boxOf(c)])); back() } }, backLabel()), h('div', { class: 'film-name' }, h('h1', null, '接成一支')), h('div', { class: 'film-acts' }, out))
  const board = h('div', { class: 'montage-board' }, row, deck, sweep, line)
  const el = h('div', { class: 'page video montage' }, head, h('div', { class: 'film' }, stage, controls, board), shelf, tune)
  const watch = new ResizeObserver(() => { arrange(); if (song) wave() })
  watch.observe(row)
  const keys = e => {
    if (e.defaultPrevented || making || e.ctrlKey || e.altKey || e.metaKey || e.target.closest?.('input, dialog')) return
    const does = { ' ': e.target.closest?.('button, a') ? null : tap, ArrowLeft: () => seek(now - 1), ArrowRight: () => seek(now + 1), Escape: open >= 0 ? () => choose(-1) : null, m: () => mute.click() }[e.key]
    if (does) { e.preventDefault(); does() }
  }
  addEventListener('keydown', keys)
  let fighting = false
  const forget = [
    hear('live', s => { const fight = s.phase === 'game'; if (fight && !fighting) { if (going) stop(); if (open >= 0) choose(-1) } fighting = fight }),   // 視窗擺在遊戲旁邊的話，開打就停下來，顯示卡全部留給遊戲
    hear('join', e => { if (!making) return; if (e.done) finished(e.done); else if (e.part != null) progress(e.part); else { reopen(); tell({ message: e.failed }) } }),
    hear('songs', async e => {
      songs = await api('songs').catch(() => songs)
      offer(e.added); tell({ message: e.failed })
      const added = e.chosen && songs.find(s => s.id === e.added)
      if (added) use(added, true)
    }),
  ]

  lay(); fill(); offer()
  stage.classList.toggle('tall', tall)
  ready(0)
  await new Promise(done => { film(0).addEventListener('loadeddata', done, { once: true }); film(0).addEventListener('error', done, { once: true }); setTimeout(done, still() ? 0 : 400) })
  // 進場：勾起來的那幾張飛下來排成一排，白線掃過去的時候，中間的圓鈕一顆一顆跳出來
  function arrive() {
    if (still()) return
    if (!flown.length) list.forEach((c, i) => play(boxOf(c), [{ opacity: 0, transform: 'translateY(16px)' }, { opacity: 1, transform: 'none' }], 620, 80 + i * 50))
    play(stage, [{ opacity: 0, transform: 'scale(.95)' }, { opacity: 1, transform: 'none' }], 820, 60)
    for (const [i, x] of [...head.children].entries()) play(x, [{ opacity: 0, transform: 'translateY(-8px)' }, { opacity: 1, transform: 'none' }], 520, 120 + i * 60)
    play(controls, [{ opacity: 0, transform: 'translateY(10px)' }, { opacity: 1, transform: 'none' }], 560, 200)
    const late = flown.length ? 680 : 420, edge = sweep.appendChild(h('b')), gone = () => edge.remove(), width = row.offsetWidth
    edge.animate([{ transform: 'none' }, { transform: `translateX(${width}px)` }], { duration: ROLL, delay: late, easing: SWEEP, fill: 'both' })
    edge.animate([{ opacity: 0 }, { opacity: 1, offset: .12 }, { opacity: 1, offset: .8 }, { opacity: 0 }], { duration: ROLL + 180, delay: late, fill: 'both' }).finished.then(gone, gone)
    for (const k of knots) {
      const when = late + reach((k.offsetLeft + 6) / width) * ROLL
      play(k, [{ opacity: 0 }, { opacity: 1 }], 200, when, 'linear')
      play(k.firstChild, [{ scale: 0 }, { scale: 1 }], 820, when, SPRING)
    }
    play(line, [{ opacity: 0 }, { opacity: 1 }], 240, late + ROLL - 120, 'linear')
  }
  let begun = false
  return {
    el,
    mount: () => alight(flown, id => boxes.get(list.find(c => c.id === id))),
    entered: () => {
      if (begun) return
      begun = true
      arrange(); seek(0); loud(); arrive()
      kept ? use(kept) : show('songs')
      if (data.joining != null && saved.making) { busy(true); progress(data.joining) }
    },
    dispose: () => { stop(); open = -1; for (const f of forget) f(); removeEventListener('keydown', keys); watch.disconnect(); near.disconnect(); for (const v of films.values()) unload(v); tune.removeAttribute('src'); tune.load(); screen.end(); small.end() },
  }
}
