// 開發用伺服器：只在本機用，讓介面可以直接在瀏覽器裡開發與檢查。
// 正式版由 C# 主程式提供同一組 /api 路徑，介面程式不用改。
// ARAMKit 的檔名帶版本與雜湊，抓過就存檔，不重複請求；請求之間至少間隔 250 毫秒。
import http from 'node:http'
import { createHash } from 'node:crypto'
import { readFile, writeFile, mkdir, stat } from 'node:fs/promises'
import { join, extname, normalize, dirname } from 'node:path'
import { fileURLToPath } from 'node:url'

const HERE = dirname(fileURLToPath(import.meta.url))
const ROOT = normalize(join(HERE, '..', '..'))
// 要看還沒換上的那一版時，用 SITE 指到那個資料夾（裡面要有 web 與 tests）；快取還是共用同一份
const SITE = process.env.SITE ? normalize(process.env.SITE) : ROOT
const WEB = join(SITE, 'web')
const CACHE = join(ROOT, '.devcache')
const PORT = Number(process.env.PORT || 5178)
const DATA = 'https://data.aramkit.com/'
// 台服統計（arammeta.com）：條款要求標來源、不轉發、每版只抓幾次，所以存檔一天，只取用得到的欄位
const TW = 'https://arammeta.com/api/'
const SPLASH = 'https://cdn.communitydragon.org/latest/champion/'

const TYPES = {
  '.html': 'text/html; charset=utf-8', '.css': 'text/css; charset=utf-8', '.js': 'text/javascript; charset=utf-8',
  '.json': 'application/json; charset=utf-8', '.webp': 'image/webp', '.png': 'image/png', '.jpg': 'image/jpeg', '.svg': 'image/svg+xml', '.ttf': 'font/ttf', '.mp4': 'video/mp4', '.wav': 'audio/wav',
}

let queue = Promise.resolve()
const inflight = new Map()

function throttled(fn) {
  const run = queue.then(fn)
  queue = run.catch(() => {}).then(() => new Promise(r => setTimeout(r, 250)))
  return run
}

async function cached(url, ext, maxAgeMs = Infinity) {
  const file = join(CACHE, createHash('sha1').update(url).digest('hex') + ext)
  try {
    const info = await stat(file)
    if (Date.now() - info.mtimeMs < maxAgeMs) return await readFile(file)
  } catch { /* 沒有快取就往下抓 */ }
  if (inflight.has(url)) return inflight.get(url)
  const job = (async () => {
    const isImage = ext !== '.json'
    const get = () => fetch(url, { headers: { 'User-Agent': 'frostline-dev' } })
    const res = await (isImage ? get() : throttled(get))
    if (!res.ok) throw Object.assign(new Error(`來源回應 ${res.status}`), { status: res.status })
    const body = Buffer.from(await res.arrayBuffer())
    await mkdir(CACHE, { recursive: true })
    await writeFile(file, body)
    return body
  })()
  inflight.set(url, job)
  try { return await job } finally { inflight.delete(url) }
}

function send(res, status, type, body, extra = {}) {
  res.writeHead(status, { 'Content-Type': type, 'Cache-Control': 'no-cache', ...extra })
  res.end(body)
}
const json = (res, status, obj) => send(res, status, TYPES['.json'], JSON.stringify(obj))
const SAFE = /^[A-Za-z0-9._/-]+$/

async function taiwan(path) {
  const day = 24 * 3600e3
  if (path === 'summary') {
    const d = JSON.parse(await cached(TW + 'tier-list.json', '.json', day))
    const slim = o => Object.fromEntries(Object.entries(o || {}).map(([id, v]) => [id, { games: v.g, winRate: v.wr, lift: v.lift ?? null, slots: v.slots ?? null, ...(v.comp?.phys != null && v.comp.magic != null && { physical: v.comp.phys, magic: v.comp.magic }) }]))
    return { version: d.patch_prefix, champions: slim(d.champs), augments: slim(d.augs) }
  }
  const id = path.match(/^champion\/(\d+)$/)?.[1]
  if (!id) return null
  const d = JSON.parse(await cached(TW + 'champions/augment-stats.json', '.json', day))
  const mine = d[id] || d.champs?.[id] || d.champions?.[id] || {}
  return Object.fromEntries(['kPrismatic', 'kGold', 'kSilver'].flatMap(k => mine[k] || []).map(a => [a.id, { games: a.g, winRate: a.wr, lift: a.lift, slots: a.slots }]))
}

// 和 Contracts.cs 的 Settings 一樣
let settings = { bracket: 'all', theme: 'system', version: 'latest', motion: 'on', font: 'sans', zoom: 100, autoAccept: false, overlaySelect: true, foeDamage: true, writeBuilds: true, overlayAugments: true, augmentStyle: 'number', tierNames: 'words', overlayRatings: true, idleFill: false, startWithWindows: false, sleepInGame: true, clips: false, clipStreak: 1, clipFolders: [], clipSounds: ['League of Legends'], clipMic: false, clipHeight: 1080, clipLimit: 20, installDirectory: null, overlayPosition: null }

// 影片和聲音要能只拿一段，不然拖不動
function part(req, res, type, body) {
  const [, a, b] = req.headers.range?.match(/^bytes=(\d+)-(\d*)$/) ?? [], from = Number(a ?? 0), to = Math.min(Number(b || Infinity), body.length - 1)
  return send(res, a ? 206 : 200, type, body.subarray(from, to + 1), { 'Accept-Ranges': 'bytes', ...(a && { 'Content-Range': `bytes ${from}-${to}/${body.length}` }) })
}

// 40 秒的假歌：小聲、大聲輪流，看得出波形
function song() {
  const rate = 8000, n = rate * 40, body = Buffer.alloc(44 + n * 2)
  body.write('RIFF', 0); body.writeUInt32LE(36 + n * 2, 4); body.write('WAVEfmt ', 8); body.writeUInt32LE(16, 16); body.writeUInt16LE(1, 20); body.writeUInt16LE(1, 22)
  body.writeUInt32LE(rate, 24); body.writeUInt32LE(rate * 2, 28); body.writeUInt16LE(2, 32); body.writeUInt16LE(16, 34); body.write('data', 36); body.writeUInt32LE(n * 2, 40)
  for (let i = 0; i < n; i++) body.writeInt16LE(Math.round(Math.sin(i * .35) * (Math.floor(i / rate / 5) % 2 ? 9000 : 2000)), 44 + i * 2)
  return body
}

const server = http.createServer(async (req, res) => {
  const url = new URL(req.url, `http://localhost:${PORT}`)
  const path = decodeURIComponent(url.pathname)
  try {
    if (path.startsWith('/api/ak/')) {
      const rel = path.slice(8)
      if (!SAFE.test(rel) || rel.includes('..') || !rel.endsWith('.json')) return json(res, 400, { error: '路徑不正確' })
      const age = rel === 'data/versions.json' ? 30 * 60e3 : Infinity
      return send(res, 200, TYPES['.json'], await cached(DATA + rel, '.json', age))
    }
    if (path.startsWith('/api/img/')) {
      const rel = path.slice(9)
      if (!SAFE.test(rel) || rel.includes('..') || !rel.startsWith('assets/')) return json(res, 400, { error: '路徑不正確' })
      return send(res, 200, TYPES[extname(rel)] || 'image/webp', await cached(DATA + rel, extname(rel) || '.webp'), { 'Cache-Control': 'max-age=31536000, immutable' })
    }
    if (path.startsWith('/api/splash/')) {
      const id = path.slice(12)
      if (!/^\d+$/.test(id)) return json(res, 400, { error: '編號不正確' })
      return send(res, 200, 'image/jpeg', await cached(`${SPLASH}${id}/splash-art/centered`, '.jpg'), { 'Cache-Control': 'max-age=31536000, immutable' })
    }
    if (path.startsWith('/api/tw/')) {
      const r = await taiwan(path.slice(8))
      return r ? json(res, 200, r) : json(res, 404, { error: '沒有這份台服資料' })
    }
    if (path === '/api/settings') {
      if (req.method === 'PUT') {
        let body = ''
        for await (const c of req) body += c
        settings = { ...settings, ...JSON.parse(body || '{}') }
      }
      return json(res, 200, settings)
    }
    // 剪好的影片用合成的假影片；可以收藏、刪除（下次重新整理會回來），不能縮短，也不會真的匯出
    const clip = path.match(/^\/api\/clips\/[^/]+\/(wide|tall|poster|strip)$/)?.[1]
    if (clip === 'poster' || clip === 'strip') return send(res, 200, TYPES['.svg'], `<svg xmlns="http://www.w3.org/2000/svg" width="${clip === 'strip' ? 2688 : 640}" height="${clip === 'strip' ? 136 : 360}"><rect width="100%" height="100%" fill="#34506f"/></svg>`)
    if (clip) return part(req, res, TYPES['.mp4'], await readFile(join(SITE, 'tests', 'fixtures', 'ui', `clip_${clip}.mp4`)))
    if (path.startsWith('/api/songs/')) return part(req, res, TYPES['.wav'], song())
    if (/^\/api\/clips\/(star|delete|restore|open|join|unjoin|tool)$/.test(path)) return json(res, 200, {})
    if (path === '/api/sources/renew') return json(res, 200, { ...JSON.parse(await readFile(join(SITE, 'tests', 'fixtures', 'ui', 'sources.json'))), asked: true, paused: false })
    if (path.startsWith('/api/')) {
      // 對局與隱藏分在開發時用假資料，檔案放 tests/fixtures/ui/
      const file = join(SITE, 'tests', 'fixtures', 'ui', path.slice(5).replace(/^norms\/\d+$/, 'norms').replace(/[^\w-]/g, '_') + '.json')
      try { return send(res, 200, TYPES['.json'], await readFile(file)) } catch { return json(res, 404, { error: '開發伺服器沒有這個介面的假資料' }) }
    }
    const rel = normalize(path === '/' ? '/index.html' : path)
    const file = join(WEB, rel)
    if (!file.startsWith(WEB)) return json(res, 403, { error: '不允許' })
    return send(res, 200, TYPES[extname(file)] || 'application/octet-stream', await readFile(file))
  } catch (e) {
    json(res, e.status || (e.code === 'ENOENT' ? 404 : 500), { error: e.message })
  }
})
server.listen(PORT, '127.0.0.1', () => console.log(`霜線開發伺服器：http://localhost:${PORT}`))
