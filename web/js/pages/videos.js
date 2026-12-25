import { h, append } from '../core/dom.js'
import { state, set, onChange } from '../core/data.js'
import { go } from '../core/router.js'
import { clock, when } from '../core/format.js'
import { hear } from '../core/host.js'
import { play, still, SWEEP } from '../core/motion.js'
import { pageHead } from '../ui/controls.js'
import { marquee } from '../ui/marquee.js'
import { toolRow } from '../ui/tool.js'
import { undo } from '../ui/undo.js'
import { load, post, file, pathOf, streak, marksOf, starButton, face, draft, keep as save, fly, flying, alight, lend, returning, condemned } from '../ui/clips.js'

const PAUSE = 140   // 滑鼠停在一格上多久才開始播（毫秒），只是經過的不算
const LEAD = 2.4    // 從第一殺前面幾秒開始播

export default async function videos() {
  let data = await load()
  const came = returning(), again = flying()   // again：從「接成一支」返回，剛剛勾的還在
  const picked = new Set(again.filter(id => data.clips.some(c => c.id === id))), cards = new Map(), heads = new Map(), names = new Map()   // 畫過的留著重用，清單變了才能從舊位置滑過去
  const el = h('div', { class: 'page videos' })
  const problem = h('p', { class: 'problem', role: 'status' })
  const need = toolRow(state.clips ? data.tool : null, spot => h('div', { class: 'need' }, h('span', null, '還缺 ffmpeg，裝好才能錄影和剪片'), spot))
  const days = h('div')

  const card = clip => {
    const name = data.hero(clip.champion)?.name ?? clip.name
    const pic = h('span', { class: 'clip-pic', data: { shared: 'film' } }, h('img', { src: file(clip, 'poster'), alt: '', draggable: 'false', decoding: 'async' }), seams(clip))
    const run = h('i', { class: 'clip-run' })
    const open = h('a', { class: 'clip-open', href: '#' + pathOf(clip), draggable: 'false', 'aria-label': `${name}${clip.label}，${clock(clip.length)}` })
    const pick = h('button', { class: 'clip-tick', type: 'button', role: 'checkbox', 'aria-checked': 'false', 'aria-label': `選取${name}${clip.label}` }, h('b', { class: 'num' }))
    const choose = () => { if (!picked.delete(clip.id)) picked.add(clip.id); mark() }
    pick.addEventListener('click', choose)
    open.addEventListener('click', e => { e.preventDefault(); picked.size || e.ctrlKey ? choose() : enter() })
    const box = h('article', { class: 'clip' + (clip.streak >= 4 || clip.parts?.length ? ' grand' : ''), data: { id: clip.id } },
      pic, open,
      h('span', { class: 'clip-text' }, h('strong', null, name), streak(clip)), h('span', { class: 'clip-len num' }, clock(clip.length)), run,
      pick, starButton(clip))
    const enter = () => {
      if (peek?.box === box && box.classList.contains('live')) { lend(clip.id, peek.film); peek = null }   // 正在播的直接帶過去
      go(pathOf(clip), { shared: pic })
    }
    box.addEventListener('pointerenter', e => { if (e.pointerType === 'mouse' && !still()) { clearTimeout(soon); soon = setTimeout(watch, PAUSE, box, clip, pic, run) } })
    box.addEventListener('pointerleave', rest)
    return box
  }

  // 合輯的封面是每一段各切一條，中間用白線隔開
  const seams = clip => { const n = Math.min(clip.parts?.length ?? 0, 6); return n > 1 ? h('span', { class: 'clip-seams' }, Array.from({ length: n - 1 }, (_, i) => h('i', { style: { '--x': (i + 1) / n } }))) : null }

  // ── 滑鼠停在哪一格，那一格就自己播起來 ──
  let soon = 0, peek = null
  function watch(box, clip, pic, run) {
    rest()
    if (!box.isConnected || document.hidden) return
    const film = h('video', { class: 'clip-film', playsInline: true, preload: 'auto', loop: true, src: file(clip, clip.wide ? 'wide' : 'tall') })
    film.muted = true
    film.currentTime = Math.max(0, (marksOf(clip)[0]?.at ?? 0) - LEAD)
    // 下面那條白線跟著走。從頭再來時重走
    let line = null
    const walk = () => {
      const left = film.duration - film.currentTime
      line?.cancel()
      if (left > 0) line = run.animate([{ transform: `scaleX(${film.currentTime / film.duration})` }, { transform: 'none' }], { duration: left * 1000, fill: 'forwards' })
    }
    film.addEventListener('playing', () => { if (peek?.film === film) { box.classList.add('live'); walk() } })
    film.addEventListener('seeked', () => { if (!film.paused) walk() })
    pic.append(film)
    film.play().catch(() => {})
    peek = { box, film, stop: () => line?.cancel() }
  }
  function rest() {
    clearTimeout(soon)
    if (!peek) return
    const { box, film, stop } = peek
    peek = null
    box.classList.remove('live')
    film.pause()
    setTimeout(() => { stop(); film.remove(); film.removeAttribute('src'); film.load() }, 340)   // 等它淡掉
  }

  function draw() {
    const keep = (kept, key, make) => { if (!kept.has(key)) kept.set(key, make()); return kept.get(key) }
    const groups = Map.groupBy(data.clips, c => when(Date.parse(c.at)))
    problem.textContent = data.problem ?? ''
    problem.hidden = !data.problem
    if (state.clips || need.hidden) need.show(state.clips ? data.tool : null)
    days.replaceChildren(...[...groups].map(([day, list]) => h('section', { class: 'day' }, keep(heads, day, () => h('h2', null, day)),
      [...Map.groupBy(list, c => c.match || c.id)].map(([match, clips]) => h('div', { class: 'clip-game' }, keep(names, match, () => title(clips[0])),
        h('div', { class: 'game-clips' }, h('div', { class: 'clips' }, clips.sort(best).map(c => keep(cards, c.id + c.version, () => card(c))))))))))
    if (!data.clips.length) days.append(none())
    for (const id of picked) if (!data.clips.some(c => c.id === id)) picked.delete(id)
    mark()
  }
  // 一場一排：左邊是那場的英雄和幾點開始打，右邊最精彩的在最前面
  const grand = c => c.streak >= 2 ? c.streak : c.peak == null ? c.streak : 1.5
  const best = (a, b) => grand(b) - grand(a) || a.at.localeCompare(b.at)
  const title = clip => {
    const [, hour, minute] = clip.match?.match(/_(\d\d)(\d\d)_/) ?? clip.at.match(/T(\d\d):(\d\d)/)
    return h('header', { class: 'clip-game-name' }, face(clip, data, 52), h('strong', null, data.hero(clip.champion)?.name ?? clip.name), h('span', { class: 'num' }, `${+hour}:${minute}`))
  }
  const none = () => h('div', { class: 'no-clips' }, h('p', null, state.clips ? '打完一場，精彩的地方會自動剪好放在這裡。' : '打的時候在背景錄，打完自動把擊殺剪成一段一段。'),
    state.clips ? null : h('button', { class: 'btn', type: 'button', onClick: () => set({ clips: true }) }, '打開自動剪片'))

  // 換了清單：走的原地化掉，還在的從舊位置滑過去補上，剛剪好的由一條白線帶出來
  const melting = new Map()   // 正在化掉的那幾格，和怎麼停下來
  function settle(change) {
    const was = new Map([...days.querySelectorAll('.clip, h2, .clip-game-name')].map(x => [x, x.getBoundingClientRect()]))
    change()
    for (const [x, stop] of melting) if (days.contains(x)) stop()   // 還沒化完就回來了：還原得很快，或根本刪不掉
    const seen = r => r.bottom > 0 && r.top < innerHeight
    if (!still()) {
      const origin = el.getBoundingClientRect()
      let turn = 0
      for (const [x, a] of was) if (!x.isConnected && seen(a)) {
        Object.assign(x.style, { position: 'absolute', left: `${a.left - origin.left}px`, top: `${a.top - origin.top}px`, width: `${a.width}px`, height: `${a.height}px`, margin: 0, pointerEvents: 'none', zIndex: 1 })
        x.classList.add('gone'); el.append(x)
        const melt = x.animate([{ opacity: 1, transform: 'none', filter: 'none' }, { opacity: 0, transform: 'scale(.9)', filter: 'brightness(1.7) blur(5px)' }], { duration: 380, delay: Math.min(turn++ * 34, 306), easing: 'cubic-bezier(.4,0,.7,.4)', fill: 'both' })
        const stop = () => { melting.delete(x); melt.cancel(); x.removeAttribute('style'); x.classList.remove('gone') }
        melting.set(x, stop)
        melt.finished.then(() => { if (melting.has(x)) { x.remove(); stop() } }, () => {})
      }
    }
    for (const x of days.querySelectorAll('.clip, h2, .clip-game-name')) {
      const a = was.get(x), b = x.getBoundingClientRect()
      if (!a) x.matches('.clip') ? reveal(x) : play(x, [{ opacity: 0, transform: 'translateY(12px)' }, { opacity: 1, transform: 'none' }], 420)
      else if (Math.abs(a.left - b.left) > .5 || Math.abs(a.top - b.top) > .5) play(x, [{ transform: `translate(${a.left - b.left}px, ${a.top - b.top}px)` }, { transform: 'none' }], 620, 60)
    }
  }
  function reveal(box) {
    play(box, [{ clipPath: 'inset(0 100% 0 0 round 10px)' }, { clipPath: 'inset(0 0 0 0 round 10px)' }], 900, 120, SWEEP)
    play(box.querySelector('.clip-pic').firstChild, [{ transform: 'scale(1.16)' }, { transform: 'none' }], 1500, 120)
    play(box, [{ transform: 'none' }, { transform: `translateX(${box.offsetWidth}px)` }], 900, 120, SWEEP, '::before')
    play(box, [{ opacity: 1 }, { opacity: 1, offset: .8 }, { opacity: 0 }], 1020, 120, 'linear', '::before')
  }
  // 看完縮回來的那一格：落定之後字才浮出來。馬上要化掉的就不寫了
  function land(doomed) {
    const box = [...days.querySelectorAll('.clip')].find(x => x.dataset.id === came)
    for (const x of box?.querySelectorAll('.clip-text, .clip-len') ?? []) doomed ? play(x, [{ opacity: 0 }, { opacity: 0 }], 1200) : play(x, [{ opacity: 0, transform: 'translateY(8px)' }, { opacity: 1, transform: 'none' }], 460, 620)
  }
  // 第一次進來：看得到的一格一格亮起來，封面慢慢落定
  function arrive() {
    let turn = 0
    for (const x of days.querySelectorAll('.clip-game-name, .clip')) {
      const r = x.getBoundingClientRect()
      if (r.top > innerHeight || turn > 14) break
      if (x.matches('.clip-game-name')) { play(x, [{ opacity: 0, transform: 'translateX(-14px)' }, { opacity: 1, transform: 'none' }], 620, turn * 48); continue }
      const late = turn++ * 48
      play(x, [{ opacity: 0, transform: 'translateY(26px)' }, { opacity: 1, transform: 'none' }], 720, late)
      play(x.querySelector('.clip-pic').firstChild, [{ transform: 'scale(1.18)' }, { transform: 'none' }], 1300, late)
    }
  }
  const refresh = async () => {
    const next = await load().catch(() => null)
    if (next && el.isConnected) settle(() => { data = next; draw() })
  }

  // ── 勾起來：接成一支，或一起刪。勾的順序就是接的順序 ──
  const count = h('strong')
  const clear = () => { picked.clear(); kept = {}; mark() }
  const picOf = id => days.querySelector(`.clip[data-id="${CSS.escape(id)}"] .clip-pic`)
  let kept = again.length ? draft() : {}   // 回來多勾一支再過去，挑好的轉場和歌都還在
  const join = h('button', { class: 'btn', type: 'button', onClick: () => { const ids = [...picked]; save({ ...kept, clips: ids }); fly(ids.map(id => [id, picOf(id)])); go('/videos/mix') } }, '接成一支')
  let leaving = null
  const bar = h('div', { class: 'clip-picked', hidden: true }, count, h('span', { class: 'grow' }),
    h('button', { class: 'btn quiet', type: 'button', onClick: clear }, '取消'), h('button', { class: 'btn quiet drop', type: 'button', onClick: () => drop([...picked]) }, '刪除'), join)
  function mark() {
    el.classList.toggle('choosing', picked.size > 0)
    for (const box of days.querySelectorAll('.clip')) {
      const on = picked.has(box.dataset.id)
      box.classList.toggle('on', on); box.querySelector('.clip-tick').setAttribute('aria-checked', String(on))
      if (on) box.querySelector('.clip-tick b').textContent = [...picked].indexOf(box.dataset.id) + 1
    }
    if (picked.size) join.hidden = picked.size < 2
    if (picked.size) {
      const more = picked.size - Number(count.dataset.n ?? 0)
      count.dataset.n = picked.size; count.textContent = `已選 ${picked.size} 支`
      if (bar.hidden || leaving) { leaving?.cancel(); leaving = null; bar.hidden = false; bar.classList.remove('going'); play(bar, [{ opacity: 0, transform: 'translateY(28px) scale(.96)' }, { opacity: 1, transform: 'none' }], 520) }
      else if (more) play(count, [{ opacity: .2, transform: `translateY(${more > 0 ? 9 : -9}px)` }, { opacity: 1, transform: 'none' }], 300)
    } else if (!bar.hidden && !leaving) {
      count.dataset.n = 0
      bar.classList.add('going')   // 還原那一條就不用等它收完才下來
      const mine = leaving = play(bar, [{ opacity: 1, transform: 'none' }, { opacity: 0, transform: 'translateY(20px) scale(.97)' }], 220)
      const away = () => { if (leaving === mine) { leaving = null; bar.hidden = true } }
      mine ? mine.finished.then(away, () => {}) : away()
    }
  }
  // ── 拖一個框，碰到的一次全部勾起來。本來就勾著的留著，新的照畫面上的順序接在後面；框縮回來，剛碰到的就放掉 ──
  let before = []
  const unframe = marquee(el, {
    items: () => days.querySelectorAll('.clip'),
    begin: () => { rest(); before = [...picked] },
    touch: boxes => {
      picked.clear()
      for (const id of [...before.filter(id => data.clips.some(c => c.id === id)), ...boxes.map(b => b.dataset.id)]) picked.add(id)
      mark()
    },
    tap: on => { if (picked.size && !on.closest('.clip, a')) clear() },   // 點一下空白就全部放掉
  })
  function drop(names) {
    settle(() => { data.clips = data.clips.filter(c => !names.includes(c.id)); draw() })
    post('delete', { names }).then(() => { refresh(); regret(names) }, async e => {   // 刪不掉的會回來，其他的照樣可以還原
      await refresh()
      problem.textContent = e.message; problem.hidden = false
      regret(names.filter(n => !data.clips.some(c => c.id === n)))
    })
  }
  const regret = names => names.length && undo(names.length > 1 ? `已刪除 ${names.length} 支` : '已刪除', async () => { await post('restore', { names }); refresh() })

  draw()
  const forget = [hear('clips', refresh), onChange(patch => { if ('clips' in patch) draw() })]
  const keys = e => {
    const does = picked.size && !e.repeat && !e.target.closest?.('input, dialog') && { Escape: clear, Delete: () => drop([...picked]) }[e.key]
    if (does) { e.preventDefault(); does() }
  }
  addEventListener('keydown', keys)
  append(el, [pageHead('影片', h('button', { class: 'textlink', type: 'button', onClick: () => post('open', {}).catch(() => {}) }, '打開資料夾'),
    h('button', { class: 'textlink', type: 'button', onClick: () => go('/settings', { focus: 'clips' }) }, '設定')), problem, need, days, bar])
  return {
    el, mount: () => alight(again, picOf), entered: async moved => {
      const doomed = condemned()
      came ? land(doomed) : again.length || arrive()
      if (doomed) { await moved?.rest(540); drop([doomed]) }   // 在播放頁按了刪除：等它縮回這一格，再從這裡化掉
    },
    // 看完回來：影片縮回它原本那一格
    home: came && (() => {
      const pic = picOf(came), r = pic?.getBoundingClientRect()
      return r && r.bottom > 70 && r.top < innerHeight - 40 ? pic : null
    }),
    dispose: () => { rest(); for (const stop of forget) stop(); need.dispose(); unframe(); removeEventListener('keydown', keys) },
  }
}
