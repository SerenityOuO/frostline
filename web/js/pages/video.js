import { h, img } from '../core/dom.js'
import { back, backLabel, go } from '../core/router.js'
import { host, send } from '../core/host.js'
import { clock } from '../core/format.js'
import { play, still, reach, EASE, SPRING, SWEEP } from '../core/motion.js'
import { segmented } from '../ui/controls.js'
import { tooltip } from '../ui/tooltip.js'
import { load, post, file, pathOf, inRow, streak, marksOf, METAL, icon, morphTo, starButton, toGame, borrow, lend, doom } from '../ui/clips.js'

const SHORTEST = 2   // 再短就沒東西看了（秒）
const LEAD = 1.5     // 點擊殺時，從前面一點點開始放
const STEP = .5      // 開頭切在每半秒一格的地方才不用重新壓，所以放開時會靠過去
const CELL = 112 / 136, HIGH = 68   // 時間軸小圖一格的寬高比，和時間軸多高
const ROLL = 860                    // 進場時那條白線從左掃到右要多久（毫秒）
const GAP = 28                      // 左右拖的時候，兩支影片中間空多少
// 直式是橫式正中間那一條、去掉最下面的技能列再放大一點點。照這個比例動，看起來就是同一個畫面被裁過去
const TALL = { ratio: 9 / 16, grow: 1.03, keep: .868 }

let early = null   // 上一支還在滑過去就又按下去的那一下：換好之後從這一下接著拖

export default async function video({ id }) {
  const data = await load()
  let clip = data.clips.find(c => c.id === id), marks = clip ? marksOf(clip) : []
  if (!clip) return { el: h('section', { class: 'page empty' }, h('h1', null, '這支影片已經不在了'), h('button', { class: 'btn', type: 'button', onClick: () => go('/videos') }, '看其他影片')) }
  const hero = data.hero(clip.champion), name = hero?.name ?? clip.name
  const came = borrow(id), given = came?.film   // 從清單點進來、或從上一支拖過來的，那支影片已經開好了
  let from = 0, to = clip.length, now = 0, tall = came?.tall ?? !clip.wide
  let leaving = false, passed = false   // 要走了。passed：是換到旁邊那一支，東西都交給它了

  // ── 上面一排 ──
  const portrait = hero && img(hero.icon, 32)
  if (portrait) portrait.loading = 'eager'
  const act = (label, onClick) => h('button', { class: 'textlink', type: 'button', onClick }, label)
  const head = h('header', { class: 'film-head' },
    h('button', { class: 'btn quiet back', type: 'button', onClick: back }, backLabel()),
    h('div', { class: 'film-name' }, toGame(clip, data, {}, portrait, h('h1', null, name)) ?? [portrait, h('h1', null, name)], streak(clip)),
    h('div', { class: 'film-acts' }, starButton(clip), act('打開資料夾', () => post('open', { name: id, tall }).catch(() => {})), act('刪除', () => remove())))

  // ── 畫面。後面那片光是同一支影片縮得很小再暈開，跟著一起動 ──
  // 清單那一格正在播的話，直接把那支拿過來用（換頁的那一刻才拿，見 mount）
  const player = () => h('video', { class: 'screen-film', playsInline: true, preload: 'auto' })
  let film = given ?? player()
  const glow = h('canvas', { class: 'screen-glow', width: 32, height: 18, 'aria-hidden': 'true' }), light = glow.getContext('2d')
  const beat = h('span', { class: 'screen-beat', 'aria-hidden': 'true' }, icon.play())
  const stage = h('div', { class: 'screen', tabindex: '-1', onClick: () => tap(), onDblclick: () => full() }, glow, h('i', { class: 'screen-dim' }), given ? null : film, beat)
  stage.style.viewTransitionName = 'film'
  // 播的時候每一格只混一點點進去，團戰時那片光才不會一閃一閃
  const shine = (part = 1) => { if (film.readyState >= 2) { light.globalAlpha = part; light.drawImage(film, 0, 0, 32, 18) } }
  const glimmer = who => { if (who === film && !who.paused && !still()) { shine(.07); who.requestVideoFrameCallback(() => glimmer(who)) } }
  function source() {
    stage.classList.toggle('tall', tall)
    film.src = file(clip, tall ? 'tall' : 'wide')
    film.currentTime = now
  }
  const unload = old => { old.pause(); old.remove(); old.removeAttribute('src'); old.load() }

  // 換橫式、直式：兩支對好時間一起播，橫的那張往中間收成直的（或從直的往兩邊拉開）。畫面不停格，聲音也不斷
  let turning = null
  /** 不等了，直接換好 */
  function settle() {
    turning?.()
    if (film.getAttribute('src') === file(clip, tall ? 'tall' : 'wide')) return
    const going = !film.paused
    source()
    if (going) start()
  }
  function reshape() {
    turning?.()
    const old = film, was = stage.getBoundingClientRect()
    if (old.getAttribute('src') === file(clip, tall ? 'tall' : 'wide')) return   // 還沒換過去就按回來
    if (old.readyState < 2 || still()) return settle()
    const next = player()
    next.volume = old.volume; next.muted = true
    next.src = file(clip, tall ? 'tall' : 'wide'); next.currentTime = old.currentTime
    let timer = 0, step = 0
    const swap = () => {
      if (next.readyState < 2 || next.seeking) return
      if (!old.paused && step++ === 0) { next.currentTime = old.currentTime + .03; return }   // 開檔的時候舊的還在播，再對一次時間
      clearTimeout(timer); next.removeEventListener('seeked', swap); next.removeEventListener('canplay', swap)
      stage.classList.toggle('tall', tall)
      film = next; wire(next)
      old.className = 'screen-shot'; old.before(next)
      if (!old.paused) next.play().catch(() => {})
      next.muted = old.muted; old.muted = true
      turning = () => { turning = null; for (const a of next.getAnimations()) a.cancel(); unload(old) }
      const { width, height } = stage.getBoundingClientRect(), high = Math.min(width, height * 16 / 9) * 9 / 16
      const done = turning, end = a => a.finished.then(() => { if (turning === done) done() }, () => {})
      if (Math.abs(was.height - height) > 1) {   // 窄視窗：整個畫面會變高，直接淡過去
        play(stage, [{ height: `${was.height}px` }, { height: `${height}px` }], 620)
        return end(old.animate([{ opacity: 1 }, { opacity: 0 }], { duration: 320, fill: 'forwards' }))
      }
      const side = (width - high * TALL.ratio / TALL.grow) / 2, long = 620
      const open = { transform: 'none', clipPath: 'inset(0 0 0 0)' }, shut = { transform: `scale(${TALL.grow})`, clipPath: `inset(0 ${side}px ${high * (1 - TALL.keep)}px ${side}px)` }
      const wide = tall ? old : next
      wide.animate(tall ? [open, shut] : [shut, open], { duration: long, easing: EASE, fill: tall ? 'forwards' : 'none' })
      end(old.animate([{ opacity: 1 }, { opacity: 0 }], { duration: tall ? 180 : 240, delay: tall ? long - 220 : 0, easing: 'linear', fill: 'both' }))
    }
    // 還沒換過去就又按了一次，或是真的開不了
    turning = () => { turning = null; clearTimeout(timer); next.removeEventListener('seeked', swap); next.removeEventListener('canplay', swap); unload(next) }
    timer = setTimeout(settle, 900)
    next.addEventListener('seeked', swap); next.addEventListener('canplay', swap)
  }

  // ── 播放 ──
  let wish = null   // 拖的時候只追最新的位置：上一次還沒跳到，就先記著
  function seek(t) {
    now = Math.min(clip.length, Math.max(0, t))
    if (film.seeking) wish = now
    else film.currentTime = now
    draw()
  }
  function start() {
    if (leaving) return
    if (now >= to - .05 || now < from - .05) seek(from)
    film.play().catch(() => {})
  }
  const toggle = () => film.paused ? start() : film.pause()
  // 點畫面或按空白鍵：畫面中間閃一下現在變成播放還是暫停
  function tap() {
    toggle()
    morphTo(beat.firstChild, film.paused)
    play(beat, [{ opacity: 0, transform: 'scale(.62)' }, { opacity: 1, transform: 'scale(1)', offset: .22 }, { opacity: 0, transform: 'scale(1.34)' }], 640)
  }
  let ticking = 0
  function tick() {
    ticking = 0
    if (film.paused) return
    const last = now
    if (!film.seeking && wish === null) now = film.currentTime
    marks.forEach((k, i) => { if (last < k.at && now >= k.at && now - last < .5) struck(i) })
    if (now >= to) { film.pause(); now = to }
    draw()
    ticking = requestAnimationFrame(tick)
  }
  const button = (label, picture, onClick, plain) => h('button', { class: 'round' + (plain ? ' plain-icon' : ''), type: 'button', 'aria-label': label, onClick }, picture)
  const go1 = button('播放', icon.play(), toggle)
  if (came?.way) morphTo(go1.firstChild, true)   // 左右換的時候一直都在播，按鈕不要閃一下
  const playing = () => { if (passed) return; morphTo(go1.firstChild, !film.paused); go1.setAttribute('aria-label', film.paused ? '播放' : '暫停'); box.classList.toggle('playing', !film.paused); stir() }
  function wire(who) {   // 換橫直式時會換一支，舊的那支之後說什麼都不理
    const on = (type, does) => who.addEventListener(type, () => { if (who === film) does() })
    on('play', () => { playing(); if (!ticking) tick(); glimmer(who) })
    on('pause', () => { playing(); draw() })
    on('seeked', () => { if (wish !== null) { film.currentTime = wish; wish = null } else if (film.paused) shine() })
    on('loadeddata', () => shine())
    on('error', () => { if (film.hasAttribute('src')) tell({ message: '這支影片打不開' }) })
    on('volumechange', () => heard())
  }

  // 音量記著，下一支照用
  const level = h('input', { class: 'volume', type: 'range', min: '0', max: '1', step: '.05', 'aria-label': '音量' })
  const mute = button('靜音', icon.loud(), () => { film.muted = !film.muted; if (!film.muted && film.volume === 0) film.volume = .5 }, true)
  film.volume = Math.min(1, Math.max(0, Number(localStorage.getItem('volume') ?? 1) || 0))
  const heard = () => {
    const off = film.muted || film.volume === 0
    mute.replaceChildren(off ? icon.mute() : icon.loud()); mute.setAttribute('aria-pressed', String(off))
    level.value = off ? 0 : film.volume; level.style.setProperty('--v', level.value)
    localStorage.setItem('volume', film.volume)
  }
  level.addEventListener('input', () => { film.muted = false; film.volume = Number(level.value) })
  wire(film)
  heard()

  // ── 播放列 ──
  const time = h('span', { class: 'num film-time' })
  const wrong = h('span', { class: 'film-wrong', role: 'status' })
  const undo = h('button', { class: 'btn quiet', type: 'button', onClick: () => { from = 0; to = clip.length; wrong.textContent = ''; draw() } }, '還原')
  const save = h('button', { class: 'btn', type: 'button', onClick: shorten }, '儲存')
  const changed = h('div', { class: 'film-save' }, undo, save)
  const shape = clip.wide && clip.tall && segmented({ label: '橫式或直式', value: tall ? 'tall' : 'wide', options: [{ value: 'wide', label: '橫式' }, { value: 'tall', label: '直式' }],
    onChange: v => { tall = v === 'tall'; reshape(); if (!document.activeElement.matches(':focus-visible')) stage.focus({ preventScroll: true }) } })
  const controls = h('div', { class: 'film-bar' }, go1, h('span', { class: 'sound' }, mute, level), time, h('span', { class: 'grow' }), wrong, changed, shape,
    button('全螢幕', icon.full(), () => full(), true))
  // 用滑鼠按過之後，空白鍵還是播放和暫停。橫式直式那兩個要等換好才拿得走焦點
  controls.addEventListener('click', e => { if (e.detail && !e.target.closest('.seg')) stage.focus({ preventScroll: true }) })

  // ── 時間軸：擊殺立在上面，兩端可以往內拉 ──
  const kills = h('div', { class: 'reel-kills' }), strip = h('div', { class: 'reel-film' })
  const grip = (side, label) => h('button', { class: `grip ${side}`, type: 'button', role: 'slider', 'aria-label': label })
  const first = grip('l', '從前面縮短'), last = grip('r', '從後面縮短')
  const ghost = h('i', { class: 'reel-ghost' }), sweep = h('i', { class: 'reel-sweep' }), line = h('i', { class: 'reel-head' }, h('b'))
  const reelBox = h('div', { class: 'reel-box' }, strip, h('i', { class: 'reel-cut' }), h('i', { class: 'reel-cut end' }), h('i', { class: 'reel-scan' }), first, last)
  const reel = h('div', { class: 'reel' }, kills, reelBox, ghost, sweep, line)
  const box = h('div', { class: `film t${METAL[Math.min(clip.streak, 5)] ?? 'D'}` }, stage, controls, reel)

  const cutFront = t => { from = Math.min(Math.max(0, t), to - SHORTEST); film.pause(); seek(from) }
  const cutBack = t => { to = Math.max(Math.min(clip.length, t), from + SHORTEST); film.pause(); seek(to) }
  const align = () => { from = Math.max(0, Math.min(Math.round(from / STEP) * STEP, Math.floor((to - SHORTEST) / STEP) * STEP)); seek(from) }
  function drag(el, move, done) {
    el.addEventListener('pointerdown', e => {
      if (e.button) return
      e.preventDefault(); el.focus({ preventScroll: true })
      const edge = strip.getBoundingClientRect(), at = m => (m.clientX - edge.left) / edge.width * clip.length
      const slide = m => move(at(m)), stop = () => { el.removeEventListener('pointermove', slide); reel.classList.remove('busy'); done?.() }
      el.setPointerCapture?.(e.pointerId)
      reel.classList.add('busy')
      if (el === strip) move(at(e))   // 抓把手時不要先跳一下
      el.addEventListener('pointermove', slide)
      el.addEventListener('lostpointercapture', stop, { once: true })
    })
  }
  drag(first, cutFront, align)
  drag(last, cutBack)
  drag(strip, t => seek(Math.min(to, Math.max(from, t))))
  strip.addEventListener('pointermove', e => { const r = strip.getBoundingClientRect(); ghost.style.translate = `${e.clientX - r.left}px 0` })
  const nudge = (el, move, step) => el.addEventListener('keydown', e => { const way = { ArrowLeft: -1, ArrowRight: 1 }[e.key]; if (way) { e.preventDefault(); move(way * step) } })
  nudge(first, d => { cutFront(from + d); align() }, STEP)
  nudge(last, d => cutBack(to + d), .1)

  function draw() {
    const part = t => String(t / clip.length)
    reel.style.setProperty('--from', part(from)); reel.style.setProperty('--to', part(to)); reel.style.setProperty('--now', part(now))
    const cut = from > .01 || to < clip.length - .01
    const text = `${clock(Math.floor(Math.max(0, now - from) + .01))}|${clock(Math.round(to - from))}`
    if (time.dataset.text !== text) { time.dataset.text = text; const [a, b] = text.split('|'); time.replaceChildren(h('b', null, a), ` / ${b}`) }
    changed.classList.toggle('on', cut); changed.inert = !cut; reel.classList.toggle('cut', cut)
    first.setAttribute('aria-valuetext', `${from.toFixed(1)} 秒`); last.setAttribute('aria-valuetext', `${to.toFixed(1)} 秒`)
    marks.forEach((k, i) => { const mark = kills.children[i].classList; mark.toggle('out', k.at < from || k.at > to); mark.toggle('past', k.at <= now + .02) })
  }

  // ── 播到擊殺的那一刻：頭像亮起來彈一下、一圈光散開，白線和畫面後面的光跟著閃 ──
  function struck(i) {
    const mark = kills.children[i]
    play(mark.firstChild, [{ scale: 1.5 }, { scale: 1 }], 820, 0, SPRING)
    play(mark, [{ opacity: .95, transform: 'scale(.9)' }, { opacity: 0, transform: 'scale(2.5)' }], 900, 0, EASE, '::after')
    play(line.firstChild, [{ transform: 'none' }, { transform: 'scale(2, 1.16)', offset: .16 }, { transform: 'none' }], 620)
    play(stage.querySelector('.screen-dim'), [{ opacity: 1 }, { opacity: 0, offset: .14 }, { opacity: 1 }], 1100)
  }
  // 小圖照時間軸多寬決定排幾格，才不會被拉扁；兩個擊殺太近時頭像各讓一點，不要疊在一起
  let sheet = null
  function arrange() {
    const width = strip.offsetWidth
    if (!width) return
    if (sheet) {
      const have = Math.round(sheet.naturalWidth / 112), want = Math.max(1, Math.round(width / (HIGH * CELL)))
      strip.replaceChildren(...Array.from({ length: want }, (_, i) => h('i', { style: {
        'background-image': `url("${sheet.src}")`, 'background-size': `${have * 100}% 100%`, 'background-position': `${have > 1 ? Math.floor((i + .5) / want * have) / (have - 1) * 100 : 0}% 0` } })))
    }
    const x = marks.map(k => k.at / clip.length * width), y = [...x]
    for (let turn = 0; turn < 12; turn++) for (let i = 1; i < y.length; i++) { const lack = 36 - (y[i] - y[i - 1]); if (lack > 0) { y[i - 1] -= lack / 2; y[i] += lack / 2 } }
    y.forEach((v, i) => kills.children[i].style.setProperty('--dx', `${Math.round(v - x[i])}px`))
  }
  function fill() {
    kills.replaceChildren(...marks.map(k => {
      const foe = data.hero(k.champion), at = clock(Math.floor(k.at))
      const b = h('button', { class: 'kill', type: 'button', 'aria-label': `${k.burst ? '爆發' : `擊殺${foe?.name ?? ''}`}，${at}`, style: { '--x': k.at / clip.length }, onClick: e => { seek(Math.max(from, Math.min(to, k.at) - LEAD)); start(); if (e.detail) stage.focus({ preventScroll: true }) } },
        k.burst ? h('span', { class: 'kill-dot bolt' }, icon.bolt()) : foe ? img(foe.icon, 30) : h('span', { class: 'kill-dot' }), h('i'))
      return tooltip(b, () => h('p', null, k.burst || foe ? h('b', null, k.burst ? '爆發' : foe.name) : null, k.burst || foe ? '　' : null, h('span', { class: 'num' }, at)))
    }))
    const picture = new Image()
    picture.onload = () => { sheet = picture; arrange() }
    picture.src = file(clip, 'strip')
    arrange()
  }
  const watch = new ResizeObserver(arrange)
  watch.observe(strip)

  // ── 縮短：存好之後，留下的那一段長回整條 ──
  function tell(e) { wrong.textContent = e.message }
  async function shorten() {
    film.pause()
    save.disabled = undo.disabled = true; save.textContent = '儲存中'; wrong.textContent = ''; reel.classList.add('saving')
    try {
      const old = clip.length, kept = from, share = (to - from) / old, was = marks
      clip = await post('trim', { name: id, from, to }); marks = marksOf(clip)
      now = Math.max(0, now - kept); from = 0; to = clip.length
      sheet = null; source(); fill(); draw()
      play(reelBox, [{ transform: `translateX(${kept / old * 100}%) scaleX(${share})`, transformOrigin: '0 0' }, { transform: 'none', transformOrigin: '0 0' }], 720)
      // 頭像跟著各自的那一格一起滑過去
      const width = strip.offsetWidth
      marks.forEach((k, i) => { if (was.some(o => Math.abs(o.at - kept - k.at) < .2)) play(kills.children[i], [{ transform: `translateX(${((k.at + kept) / old - k.at / clip.length) * width}px)` }, { transform: 'none' }], 720) })
    } catch (e) { tell(e) }
    save.disabled = undo.disabled = false; save.textContent = '儲存'; reel.classList.remove('saving')
  }

  // ── 進場：影片從封面長大的同時，白線從左掃到右，時間軸跟在它後面出現，掃過擊殺時頭像一顆一顆跳出來 ──
  function arrive() {
    if (still()) return
    const way = came?.way   // 從旁邊那支拖過來的：按鈕本來就在，只有名字跟著同一個方向進來
    if (way) play(head.children[1], [{ opacity: 0, transform: `translateX(${way * 30}px)` }, { opacity: 1, transform: 'none' }], 460)
    else {
      for (const [i, x] of [...head.children].entries()) play(x, [{ opacity: 0, transform: 'translateY(-8px)' }, { opacity: 1, transform: 'none' }], 520, 120 + i * 60)
      play(controls, [{ opacity: 0, transform: 'translateY(10px)' }, { opacity: 1, transform: 'none' }], 560, 200)
    }
    const late = way ? 0 : 180, edge = sweep.appendChild(h('b')), gone = () => edge.remove()
    play(reelBox, [{ clipPath: 'inset(-12px 100% -12px 0)' }, { clipPath: 'inset(-12px 0 -12px 0)' }], ROLL, late, SWEEP)
    edge.animate([{ transform: 'none' }, { transform: `translateX(${strip.offsetWidth}px)` }], { duration: ROLL, delay: late, easing: SWEEP, fill: 'both' })
    edge.animate([{ opacity: 0 }, { opacity: 1, offset: .12 }, { opacity: 1, offset: .8 }, { opacity: 0 }], { duration: ROLL + 180, delay: late, fill: 'both' }).finished.then(gone, gone)
    marks.forEach((k, i) => {
      const at = late + reach(k.at / clip.length) * ROLL, mark = kills.children[i]
      play(mark, [{ opacity: 0 }, { opacity: 1 }], 120, at, 'linear')
      play(mark.firstChild, [{ scale: .2 }, { scale: 1 }], 760, at, SPRING)
      play(mark.lastChild, [{ transform: 'scaleY(0)' }, { transform: 'none' }], 420, at + 60)
    })
    play(line, [{ opacity: 0 }, { opacity: 1 }], 240, late + ROLL - 120, 'linear')
  }
  // 從清單帶過來的：影片長大的時候，畫面很快倒回最前面，再從頭播
  function rewind() {
    const far = now, begun = performance.now(), long = 560
    if (still() || far < .3) { seek(0); return start() }
    const step = t => {
      if (!box.isConnected) return
      const k = Math.min(1, (t - begun) / long)
      seek(far * (1 - k * k * (3 - 2 * k)))
      if (k < 1) requestAnimationFrame(step); else start()
    }
    requestAnimationFrame(step)
  }

  // ── 全螢幕：視窗自己鋪滿整個螢幕（瀏覽器的全螢幕在 WebView2 裡會被拒絕）。先暗下來、換好大小再亮起來，視窗跳動就看不到 ──
  let filled = !!came?.full
  box.classList.toggle('full', filled)
  const curtain = h('i', { class: 'curtain' })
  async function full(on = !filled) {
    if (on === filled) return
    filled = on
    const move = !still()
    if (move) { box.append(curtain); await curtain.animate([{ opacity: 0 }, { opacity: 1 }], { duration: 150, easing: 'ease-in', fill: 'forwards' }).finished.catch(() => {}) }
    if (!box.isConnected) return
    const sized = new Promise(done => { addEventListener('resize', done, { once: true }); setTimeout(done, host ? 400 : 0) })
    sink(0, 0); box.classList.toggle('full', on); send('full', on)
    await sized
    stir(); arrange(); stage.focus({ preventScroll: true })
    if (!move) return
    await new Promise(done => { requestAnimationFrame(() => requestAnimationFrame(done)); setTimeout(done, 120) })
    play(stage, [{ transform: `scale(${on ? .955 : 1.04})` }, { transform: 'none' }], 720)
    curtain.animate([{ opacity: 1 }, { opacity: 0 }], { duration: 420, easing: 'ease-out', fill: 'forwards' }).finished.then(() => { if (filled === on) curtain.remove() }, () => {})
  }
  let calm = 0
  function stir() {
    box.classList.remove('calm')
    clearTimeout(calm)
    calm = setTimeout(() => { if (!film.paused && !reel.classList.contains('busy')) box.classList.add('calm') }, 2200)
  }
  box.addEventListener('pointermove', stir)

  // ── 按住畫面往旁邊拖：往左是下一支、往右是上一支，順序和清單一樣。兩支排在一起跟著手走，放開才滑過去；不夠遠就彈回來 ──
  const row = inRow(data.clips), spot = row.findIndex(c => c.id === id)
  let aside = null   // 旁邊那一支，開始拖才打開
  // 影片照比例縮在畫面裡，兩邊常常空著（直式空很多）。照真正看得到的寬度排，兩支才會一直貼著走
  const span = upright => Math.min(stage.clientWidth, stage.clientHeight * (upright ? TALL.ratio : 16 / 9))
  const apart = () => (span(tall) + span(aside.tall)) / 2 + GAP
  /** 兩支都放到拖過去的位置，long：花幾毫秒滑到。旁邊那支開始拖才淡進來，gone：換過去了，原本那支最後淡掉，空著的兩邊才不會突然多一塊、少一塊 */
  const place = (pull, long = 0, gone = false) => [[film, pull, gone ? 0 : 1], ...aside ? [[aside.film, pull + aside.way * apart(), Math.min(1, Math.abs(pull) / 60)]] : []].map(([v, x, clear]) => {
    const was = { transform: v.style.transform || 'none', opacity: v.style.opacity || 1 }
    v.style.transform = x ? `translateX(${x}px)` : ''; v.style.opacity = clear < 1 ? clear : ''
    return long ? play(v, [was, ...clear ? [] : [{ opacity: was.opacity, offset: .5 }], { transform: v.style.transform || 'none', opacity: clear }], long) : null
  })
  const drop = () => { if (aside) unload(aside.film); aside = null }
  function lookAside(way) {
    if (aside?.way === way) return
    drop()
    const next = row[spot + way]
    if (!next) return
    const upright = tall ? next.tall : !next.wide, v = player()   // 正在看直式，就接著看直式
    v.className = 'screen-shot'; v.muted = true; v.src = file(next, upright ? 'tall' : 'wide')
    beat.before(v)
    aside = { way, clip: next, tall: upright, film: v }
  }
  function leave() {
    const { way, clip: next, tall, film: v } = aside
    leaving = passed = true
    film.pause()
    const slid = Promise.allSettled(place(-way * apart(), 380, true).map(a => a?.finished))
    const melt = () => { if (box.isConnected && v.readyState >= 2) { light.globalAlpha = .12; light.drawImage(v, 0, 0, 32, 18) } if (box.isConnected) requestAnimationFrame(melt) }   // 後面那片光也慢慢換過去
    if (!still()) melt()
    lend(next.id, v, { tall, full: filled, muted: film.muted, way })
    go(pathOf(next), { instead: true, after: slid })
  }
  // ── 按住往下拖是回清單：整個畫面跟著手走、越拖越小，旁邊的東西淡掉；放開就從那裡縮回自己那一格，不夠遠就彈回來 ──
  const sunk = () => Math.min(1, Math.max(0, new DOMMatrix(getComputedStyle(stage).transform).f) / stage.clientHeight)
  function sink(x, y, long = 0) {
    const was = getComputedStyle(stage).transform, far = Math.min(1, Math.max(0, y) / stage.clientHeight)
    stage.style.transform = x || y ? `translate(${x}px, ${y}px) scale(${1 - far * .5})` : ''
    for (const el of [head, controls, reel]) {
      const clear = getComputedStyle(el).opacity
      el.style.opacity = far ? Math.max(0, 1 - far * 2.5) : ''
      if (long) play(el, [{ opacity: clear }, {}], long)
    }
    return long ? play(stage, [{ transform: was }, { transform: 'none' }], long) : null
  }
  function grab(e) {
    let moving = false, down = false, caught = 0, pull = 0, fast = 0, last = e
    const slide = m => {
      if (leaving || !box.isConnected) return stop(m)
      const dx = m.clientX - e.clientX, dy = m.clientY - e.clientY
      if (!moving) {
        down = dy >= 8 && dy > Math.abs(dx)
        if (!down && (Math.abs(dx) < 8 || Math.abs(dx) < Math.abs(dy))) return
        moving = true
        if (down) {
          caught = new DOMMatrix(getComputedStyle(stage).transform)   // 還在彈回來就又抓住了
          for (const el of [stage, head, controls, reel]) for (const a of el.getAnimations()) a.cancel()
          stage.classList.add('sinking')
        } else {
          caught = new DOMMatrix(getComputedStyle(film).transform).e   // 還在彈回來就又抓住了：從現在的位置接著拖
          for (const v of [film, aside?.film]) for (const a of v?.getAnimations() ?? []) a.cancel()
        }
        settle(); stage.setPointerCapture?.(e.pointerId); stage.classList.add('held')
      }
      if (down) {
        pull = caught.f + dy
        fast = fast * .4 + (m.clientY - last.clientY) / Math.max(1, m.timeStamp - last.timeStamp) * .6
        last = m
        sink(caught.e + dx, Math.max(pull, 0))
        return
      }
      pull = caught + dx
      lookAside(pull < 0 ? 1 : -1)
      pull = aside ? Math.sign(pull) * Math.min(Math.abs(pull), apart()) : pull / 4   // 那一邊沒有了：只拉得動一點點
      fast = fast * .4 + (m.clientX - last.clientX) / Math.max(1, m.timeStamp - last.timeStamp) * .6
      last = m
      place(pull)
    }
    const stop = u => {
      removeEventListener('pointermove', slide); removeEventListener('pointerup', stop); removeEventListener('pointercancel', stop)
      stage.classList.remove('held')
      if (!moving || leaving || !box.isConnected) return
      // 拖完放開不算按下去
      const block = c => { c.preventDefault(); c.stopPropagation() }
      addEventListener('click', block, { capture: true, once: true })
      setTimeout(() => removeEventListener('click', block, { capture: true }), 0)
      const flick = u.timeStamp - last.timeStamp < 80 && Math.abs(fast) > .5 && fast * pull > 0   // 輕輕一甩也算
      if (down) {
        if (u.type === 'pointerup' && (flick || sunk() > .2)) return void home()
        sink(0, 0, 420)?.finished.then(() => { if (!stage.matches('.held')) stage.classList.remove('sinking') }, () => {}) ?? stage.classList.remove('sinking')
        return
      }
      if (aside && u.type === 'pointerup' && (flick || Math.abs(pull) > apart() * .2)) return leave()
      const mine = aside
      Promise.allSettled(place(0, 420).map(a => a?.finished)).then(() => { if (mine && aside === mine && !stage.matches('.held')) drop() })
    }
    addEventListener('pointermove', slide); addEventListener('pointerup', stop); addEventListener('pointercancel', stop)
  }
  // 從清單長大的那半秒整頁蓋著一層，按到的是最外面；從旁邊滑過來還沒停也一樣要抓得住：直接到位，這一下接著拖
  function press(e) {
    const r = stage.getBoundingClientRect(), over = e.target === document.documentElement && e.clientX > r.left && e.clientX < r.right && e.clientY > r.top && e.clientY < r.bottom
    if (e.button || !over && !stage.contains(e.target) || reel.classList.contains('saving')) return
    if (!leaving) return grab(e)
    if (!passed) return
    early = e
    for (const type of ['pointerup', 'pointercancel']) addEventListener(type, () => { early = null }, { once: true })
    for (const v of [film, aside.film]) for (const a of v.getAnimations()) a.finish()
  }

  // 清單帶過來的那支本來就在播，沿用；沒有的話等第一格畫面好了再換頁，才不會先黑一下
  if (given) { now = film.currentTime; stage.classList.toggle('tall', tall) }
  else {
    source()
    if (!still()) await new Promise(done => { film.addEventListener('loadeddata', done, { once: true }); film.addEventListener('error', done, { once: true }); setTimeout(done, 300) })
  }

  // 回清單、縮回自己那一格。全螢幕的話先縮回來
  async function home(then) {
    if (leaving || reel.classList.contains('saving')) return
    leaving = true
    film.pause()
    if (filled) await full(false)
    then?.(); back()
  }
  const remove = () => home(() => doom(id))   // 縮回去之後從那裡化掉，下面會出現還原

  const keys = e => {
    if (e.defaultPrevented || leaving || e.ctrlKey || e.altKey || e.metaKey || e.target.closest?.('dialog')) return
    if (e.key === 'Delete' && !e.repeat) { e.preventDefault(); return void remove() }   // 剛拉過音量，焦點還在上面也要有用
    if (e.target.closest?.('input')) return
    const does = { ' ': e.target.closest?.('button, a') ? null : tap, ArrowLeft: () => seek(Math.max(from, now - 1)), ArrowRight: () => seek(Math.min(to, now + 1)), f: () => full(), Escape: filled ? () => full(false) : null, m: () => mute.click() }[e.key]
    if (!does) return
    e.preventDefault(); stir(); does()
  }

  fill(); draw()
  let begun = false
  return {
    el: h('div', { class: 'page video' }, head, box), title: name,
    mount: () => { if (given) { now = film.currentTime; film.className = 'screen-film'; film.style.transform = film.style.opacity = ''; film.loop = false; film.muted = !!came.muted; stage.insertBefore(film, beat); film.pause(); if (came.way) shine() } },
    entered: () => {
      if (begun) return
      begun = true
      addEventListener('keydown', keys); addEventListener('pointerdown', press)
      arrive(); given ? rewind() : start()   // 點進來就是要看
      if (film.error) tell({ message: '這支影片打不開' })
      if (early) grab(early)
      early = null
    },
    dispose: () => { turning?.(); if (!passed) { drop(); if (filled) send('full', false) } removeEventListener('keydown', keys); removeEventListener('pointerdown', press); watch.disconnect(); clearTimeout(calm); film.pause(); film.removeAttribute('src'); film.load() },
  }
}
