// 跑全部測試，C# 和網頁一起。用法：node tools/test.mjs [關鍵字] [--app|--web] [--say]
//   關鍵字只跑名字裡有它的；--app 只跑 C#，--web 只跑網頁；--say 連測試自己印的字（量到幾毫秒那種）也印出來。
// 很多項同時跑，長的先開始，最後才不會剩一項在拖。C# 的大多在等（等下一次輪詢、等動畫），可以開很多；網頁的真的吃處理器，看電腦還有沒有空再多開。
// 量時間、量處理器的排最後，等安靜下來才跑。每一項花多久記在 .build/test-times.json，下次照這個排；這次各在什麼時候跑的在 .build/test-last.json。
// 使用者在排隊到打完之間不跑，跑到一半他開始排隊也會停。整台電腦同時只有一份在跑，後來的會等；優先順序調低，不搶他正在用的程式。
import { execFile, spawn } from 'node:child_process'
import { existsSync, mkdirSync, readFileSync, readdirSync, rmSync, statSync, utimesSync, writeFileSync } from 'node:fs'
import { readFile, rm } from 'node:fs/promises'
import { run } from 'node:test'
import os from 'node:os'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { launch } from '../tests/web/browser.mjs'

const ROOT = fileURLToPath(new URL('../', import.meta.url)), WEB = join(ROOT, 'tests', 'web'), TIMES = join(ROOT, '.build', 'test-times.json')
const LOCK = join(os.tmpdir(), 'frostline-tests.lock')
const flags = process.argv.slice(2).filter(a => a.startsWith('--')), want = process.argv.slice(2).filter(a => !a.startsWith('--')).join(' ')
const cores = os.availableParallelism()
const HANDS = Math.min(18, Math.ceil(cores * (flags.some(f => f === '--app') ? 1.2 : .9)))   // C# 同時幾個行程：一個約 250 MB。和網頁一起跑時少開幾個，反正網頁比較晚好
const WINDOWS = Math.max(1, Math.floor(cores / 2))       // 網頁同時最多幾份，至少一半；處理器滿了就先不開新的
const EDGES = Math.min(3, WINDOWS)                       // 共用幾個瀏覽器：一個省記憶體，但它的主行程一次只做一件事，大家都得排它
const PART = 10e3                                        // 網頁一個檔太長就拆開，一份大約這麼久
const STUCK = 150e3                                      // C# 一項這麼久沒回來就當作卡死
const wait = ms => new Promise(r => setTimeout(r, ms)), began = performance.now(), since = () => Math.round((performance.now() - began) / 1000)
const escape = s => s.replace(/[.*+?^${}()|[\]\\/]/g, '\\$&'), exactly = names => new RegExp(`^(?:${names.map(escape).join('|')})$`)
const read = file => { try { return JSON.parse(readFileSync(file, 'utf8')) } catch { return {} } }

const times = read(TIMES), took = {}, done = [], total = { app: 0, web: 0 }
let edges = [], stopped = ''

// 整台電腦的處理器忙不忙（0～1），包含使用者正在用的程式
let busy = 0
const ticks = () => os.cpus().reduce(([idle, all], { times: t }) => [idle + t.idle, all + t.user + t.nice + t.sys + t.idle + t.irq], [0, 0])
let before = ticks()
setInterval(() => { const now = ticks(); busy = 1 - (now[0] - before[0]) / (now[1] - before[1] || 1); before = now }, 400).unref()

// ── 什麼時候可以跑 ──

const LOG = join(process.env.LOCALAPPDATA ?? '', 'Programs/Frostline/data/logs/frostline.log')
const programs = () => new Promise(r => execFile('tasklist', ['/NH', '/FO', 'CSV'], { encoding: 'latin1', windowsHide: true, maxBuffer: 1e7 }, (_, out) => r(out ?? '')))
let running = '', looked = -Infinity
/** 使用者在玩就回原因：遊戲開著，或他的霜線說他在排隊到對局之間。看開著哪些程式一次要 0.4 秒處理器，10 秒才看一次；紀錄檔很小，每次都看 */
async function playing() {
  if (performance.now() - looked > 10e3) { looked = performance.now(); running = await programs() }
  if (running.includes('"League of Legends.exe"')) return '遊戲開著'
  if (!running.includes('"Frostline.exe"')) return ''
  const phase = (await readFile(LOG, 'utf8').catch(() => '')).split('遊戲階段：').pop().split(/\r?\n/)[0]
  return ['排隊', '找到對局', '選角', '載入', '對局中'].includes(phase) ? `他在${phase}` : ''
}
/** 排到自己才回來。正在跑的那一份每 3 秒碰一下鎖，15 秒沒動靜就是它已經不在了 */
async function turn() {
  for (let said = ''; ; await wait(1000)) {
    let why = await playing()
    if (why) why += '，等他打完'
    else try { writeFileSync(LOCK, String(process.pid), { flag: 'wx' }); break } catch (e) {
      if (e.code !== 'EEXIST') throw e
      const age = Date.now() - (statSync(LOCK, { throwIfNoEntry: false })?.mtimeMs ?? 0)
      if (age > 15e3) { rmSync(LOCK, { force: true }); continue }
      why = '另一份測試正在跑，等它跑完'
    }
    if (why !== said) console.log(said = why)
  }
  setInterval(() => { try { utimesSync(LOCK, new Date(), new Date()) } catch { } }, 3000).unref()
  process.on('exit', () => rmSync(LOCK, { force: true }))
}
async function stop(why) {
  stopped = why
  clearInterval(progress)
  console.log(`${why}，先停。跑完的 ${done.length} 項裡有 ${done.filter(r => r.error).length} 項沒過。`)
  for (const h of hands) h.kill()
  await Promise.all(edges.map(e => e.close()))
  process.exit(3)
}

// ── C# ──

const hands = new Set()
/** 一個幫手行程：給它一個編號，跑完回一行 */
function hand(exe, n) {
  const p = spawn(exe, ['--hand'], { cwd: ROOT, windowsHide: true, env: { ...process.env, FROSTLINE_HAND: String(n) } })
  let rest = '', said = [], answer = null, timer = 0
  const reply = r => { clearTimeout(timer); const to = answer; answer = null; to?.({ ...r, said }); said = [] }
  const hear = d => {
    const lines = (rest + d).split(/\r?\n/)
    rest = lines.pop()
    for (const line of lines) { const [words, result] = line.split('\x1e'); if (words) said.push(words); if (result) reply(JSON.parse(result)) }
  }
  p.stdout.setEncoding('utf8').on('data', hear)
  p.stderr.setEncoding('utf8').on('data', d => said.push(d.trimEnd()))
  p.stdin.on('error', () => { })
  p.on('exit', code => { hands.delete(me); me.dead = true; reply({ error: `測試程式自己關掉了（${code}）` }) })
  const me = {
    dead: false, kill: () => p.kill(), end: () => p.stdin.end(),
    run: i => new Promise(r => { answer = r; timer = setTimeout(() => { reply({ error: `${STUCK / 1000} 秒沒有動靜` }); p.kill() }, STUCK); p.stdin.write(`${i}\n`) }),
  }
  hands.add(me)
  return me
}
const tell = (file, args) => new Promise(r => { const p = spawn(file, args, { cwd: ROOT, windowsHide: true }); let out = ''; for (const s of [p.stdout, p.stderr]) s.setEncoding('utf8').on('data', d => { out += d }); p.on('close', code => r({ code, out })) })

async function app() {
  const built = await building
  const notes = [...new Set(built.out.split(/\r?\n/).filter(l => /(error|warning) [A-Z]+\d+/.test(l)))]
  if (notes.length) console.log(notes.join('\n'))
  if (built.code) { done.push({ name: '建置', error: '沒有成功' }); return }
  const bin = join(ROOT, 'app/Frostline.Tests/bin/Release'), exe = readdirSync(bin).map(d => join(bin, d, 'Frostline.Tests.exe')).filter(existsSync).sort((a, b) => statSync(b).mtimeMs - statSync(a).mtimeMs)[0]
  // 中途被停掉的那幾次，沒有機會清自己的資料夾
  const data = join(exe, '..', 'test-data')
  for (const d of existsSync(data) ? readdirSync(data).map(d => join(data, d)) : []) if (statSync(d).mtimeMs < Date.now() - 30 * 60e3) rm(d, { recursive: true, force: true }).catch(() => { })
  const tests = (await tell(exe, ['--list'])).out.split(/\r?\n/).filter(Boolean).map((l, i) => ({ i, ...JSON.parse(l) }))
  const mine = tests.filter(t => t.name.replace('：', ' ').toLowerCase().includes(want.replace('：', ' ').toLowerCase()))
  total.app = mine.length
  console.log(`建置好了，${since()} 秒`)
  const cost = t => times[t.name] ?? 1500, groups = Object.values(Object.groupBy(mine.filter(t => !t.quiet), t => t.together ?? t.i))
  const some = (many, jobs) => pool({ many }, jobs, g => g.reduce((n, t) => n + cost(t), 0), n => {
    let one = null
    return {
      async work(group) { for (const t of group) { if (!one || one.dead) one = hand(exe, n); note({ kind: 'app', lane: n, t, name: t.name, ...await one.run(t.i) }) } },
      end: () => one?.end(),
    }
  })
  await some(HANDS, groups)
  return { exe, async quiet() {
    const jobs = mine.filter(t => t.quiet).map(t => [t])
    for (let i = 0; i < 20 && jobs.length && busy > .5; i++) await wait(250)
    await some(4, jobs)
  } }
}

// ── 網頁 ──

const ERRORS = /頁面沒有出錯$/   // 檔尾那一項看的是前面有沒有出過錯，拆開時每一份都要有
async function web(edge, { file, only, skip }) {
  const got = [], said = []
  for await (const { type, data } of run({ files: [join(WEB, file)], testNamePatterns: only, testSkipPatterns: skip, concurrency: 1, timeout: 120e3, env: { ...process.env, FROSTLINE_EDGE: edge.url } })) {
    if (type === 'test:stderr') said.push(data.message.trimEnd())
    if (type !== 'test:pass' && type !== 'test:fail' || data.nesting || data.skip !== undefined) continue
    const { error, duration_ms } = data.details, why = error?.cause ?? error, whole = data.name.endsWith(file)   // 整個檔的：跑到一半自己停掉
    got.push({ kind: 'web', file, name: whole ? `${file} 整個檔` : `${file} › ${data.name}`, test: data.name, whole, ms: Math.round(duration_ms), said: whole ? said : [],
      error: type === 'test:pass' ? null : whole ? `跑到一半停掉了（${error?.exitCode ?? ''}${error?.signal ?? ''} ${error?.failureType ?? ''}）\n${said.join('\n')}` : String(why?.message ?? why ?? '沒過') })
  }
  return got
}
/** 每一份都會跑「頁面沒有出錯」，只算一次 */
const keep = got => { for (const r of got) if (!ERRORS.test(r.test) || r.error || !done.some(d => d.name === r.name)) note(r) }
async function pages() {
  const jobs = []
  for (const file of readdirSync(WEB).filter(f => f.endsWith('.test.mjs'))) {
    const known = Object.keys(times).filter(k => k.startsWith(`${file} › `)).map(k => k.slice(file.length + 3))
    if (want && !file.includes(want)) {
      if (known.some(n => n.includes(want)) || readFileSync(join(WEB, file), 'utf8').includes(want)) jobs.push({ file, only: [new RegExp(escape(want), 'i')], cost: 5e3, known: [] })
      continue
    }
    // 太長的檔照上次的時間拆成幾份。最後一份是「其他份沒有的全部」，所以新加的測試一定有人跑
    const cost = n => times[`${file} › ${n}`] ?? 1500, plain = known.filter(n => !ERRORS.test(n)), sum = plain.reduce((n, x) => n + cost(x), 0)
    const parts = Array.from({ length: Math.max(1, Math.min(plain.length, Math.round(sum / PART))) }, () => ({ names: [], cost: 0 }))
    for (const n of plain.toSorted((a, b) => cost(b) - cost(a))) { const p = parts.reduce((a, b) => (b.cost < a.cost ? b : a)); p.names.push(n); p.cost += cost(n) }
    parts.forEach((p, i) => jobs.push({ file, cost: p.cost || 20e3, known: p.names, ...(i ? { only: [exactly(p.names), ERRORS] } : parts.length > 1 && { skip: [exactly(parts.slice(1).flatMap(x => x.names))] }) }))
    total.web += known.length
  }
  if (!jobs.length) return
  await Promise.race([building, wait(6000)])   // 建置先跑，它好了 C# 的才能開始；網頁晚幾秒沒差
  edges = await Promise.all(Array.from({ length: Math.min(EDGES, jobs.length) }, launch))
  await pool({ many: WINDOWS, sure: Math.ceil(WINDOWS / 2) }, jobs, j => j.cost, n => ({
    async work(job) {
      const { file, known } = job, got = await web(edges[n % edges.length], job), lost = known.filter(n => !got.some(r => r.test === n)), died = got.find(r => r.whole)
      if (died) Object.assign(died, { job, lost })   // 最後會把這一份整個重跑
      keep(got)
      if (died) return
      if (lost.length) console.log(`${file} 上次有、這次沒有的：${lost.join('、')}`)   // 改名或刪掉的。不是自己刪的就要查
      for (const n of lost) delete times[`${file} › ${n}`]
    },
  }))
}

// ── 一起跑 ──

/** 長的先開始，同時最多 many 份。超過 sure 的那幾份，處理器快滿的時候先不開新的；記憶體剩不到一成半時大家都先等 */
async function pool({ many, sure = many }, jobs, cost, lane) {
  const left = jobs.toSorted((a, b) => cost(b) - cost(a))
  await Promise.all(Array.from({ length: Math.min(many, left.length) }, async (_, n) => {
    const { work, end } = lane(n)
    while (left.length) {
      while (left.length && n && (n >= sure && busy > .9 || os.freemem() < os.totalmem() * .15)) await wait(300)
      if (n >= sure) busy = 1   // 一次只多開一份，等下一次看過處理器再說
      const job = left.shift()
      if (job) await work(job)
    }
    end?.()
  }))
}
function note(r) {
  r.end = performance.now() - began
  done.push(r)
  if (!r.error) took[r.name] = r.ms
  if (flags.includes('--say') && r.said.length) console.log(`${r.name}\n    ${r.said.join('\n    ')}`)
}
const seconds = ms => `${(ms / 1000).toFixed(1)} 秒`, count = kind => done.filter(r => r.kind === kind && !r.whole).length

os.setPriority(os.constants.priority.PRIORITY_BELOW_NORMAL)
await turn()
const from = since(), building = flags.includes('--web') ? null : tell('dotnet', ['build', 'app/Frostline.Tests', '-c', 'Release', '-v', 'q', '-nologo'])
const watch = setInterval(async () => { const why = await playing(); if (why && !stopped) await stop(why) }, 3000)
const progress = setInterval(() => console.log(`${since()} 秒：C# ${count('app')}／${total.app || '？'}、網頁 ${count('web')}／${total.web || '？'}`), 15e3)
const [csharp] = await Promise.all([building && app(), flags.includes('--app') ? null : pages()])
await csharp?.quiet()
clearInterval(progress)

// 很多項一起跑時電腦比較忙，沒過的等大家都跑完、安靜下來，再各自重跑一次；兩次都沒過才算沒過
const failed = done.filter(r => r.error)
if (failed.length) console.log(`${since()} 秒：都跑完了，沒過的 ${failed.length} 項再跑一次`)
await pool({ many: 3 }, failed, r => r.ms ?? 0, n => ({ work: r => again(r, HANDS + n) }))
async function again(r, n) {
  if (r.kind === 'app') { const one = hand(csharp.exe, n); r.again = await one.run(r.t.i); one.end() }
  if (r.kind !== 'web') return
  // 整個檔跑到一半停掉的，那一份全部重來，上次沒跑到的也要有
  const got = await web(edges[0], r.job ?? { file: r.file, only: ERRORS.test(r.test) ? undefined : [exactly([r.test]), ERRORS] }), names = got.map(x => x.test), lost = (r.lost ?? []).filter(n => !names.includes(n))
  if (r.job) { const had = done.filter(d => d.file === r.file).map(d => d.test); keep(got.filter(x => !x.whole && !had.includes(x.test))) }
  r.again = got.find(x => x.error) ?? (lost.length || !got.length ? { error: `重跑時沒有：${lost.join('、') || r.name}` } : got[0])
}
clearInterval(watch)
await Promise.all(edges.map(e => e.close()))

const bad = failed.filter(r => !r.again || r.again.error), shaky = failed.filter(r => r.again && !r.again.error)
mkdirSync(join(ROOT, '.build'), { recursive: true })
if (!stopped) writeFileSync(TIMES, JSON.stringify(want || flags.includes('--app') || flags.includes('--web') || bad.length ? { ...times, ...took } : took, null, 1))
writeFileSync(join(ROOT, '.build', 'test-last.json'), JSON.stringify(done.map(({ name, ms, cpu, end, lane, error }) => ({ name, lane, from: Math.round(end - ms), ms, cpu, error: error ?? undefined })), null, 1))
for (const r of shaky) console.log(`一起跑時沒過、單獨跑有過：${r.name}\n    ${r.error.split('\n').slice(0, 4).join('\n    ')}`)
for (const r of bad) console.log(`沒過：${r.name}\n    ${[...(r.again?.said ?? []), r.again?.error ?? r.error].join('\n    ')}`)
if (flags.includes('--say')) console.log(`最吃處理器的：${done.filter(r => r.cpu).toSorted((a, b) => b.cpu - a.cpu).slice(0, 12).map(r => `${seconds(r.cpu)} ${r.name.slice(0, 40)}`).join('；')}\nC# 一共用了處理器 ${seconds(done.reduce((n, r) => n + (r.cpu ?? 0), 0))}`)
console.log(`最久的：${done.filter(r => r.ms).toSorted((a, b) => b.ms - a.ms).slice(0, 5).map(r => `${seconds(r.ms)} ${r.name.slice(0, 40)}`).join('；')}`)
console.log(done.length ? `C# ${count('app')} 項、網頁 ${count('web')} 項，${bad.length ? `沒過 ${bad.length} 項` : '全過'}，花了 ${since() - from} 秒` : `一項都沒跑到${want ? `：沒有名字裡有「${want}」的測試` : ''}`)
process.exit(bad.length || !done.length ? 1 : 0)
