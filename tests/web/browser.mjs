// 開一個無畫面模式的 Edge，和正式版 WebView2 同一顆引擎。單獨跑一個測試檔時自己開；tools/test.mjs 只開一個，大家各用一個視窗，省記憶體也不用一直開關。
import { spawn } from 'node:child_process'
import { existsSync } from 'node:fs'
import { mkdtemp, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'

const EDGE = ['C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', 'C:/Program Files/Microsoft/Edge/Application/msedge.exe'].find(existsSync)

// 瀏覽器不准連的埠號（Node 的 WebSocket 也是）。有些電腦自動分配的從 1024 開始，會抽到；抽到的話每一頁都開不起來
export const BLOCKED = new Set([1719, 1720, 1723, 2049, 3659, 4045, 4190, 5060, 5061, 6000, 6566, 6665, 6666, 6667, 6668, 6669, 6679, 6697, 10080])

/** 回傳 { url, pid, profile, close }；url 是控制整個瀏覽器的那條連線 */
export async function launch() {
  for (;;) {
    const edge = await start()
    if (!BLOCKED.has(Number(new URL(edge.url).port))) return edge
    await edge.close()
  }
}
async function start() {
  const profile = await mkdtemp(join(tmpdir(), 'frostline-web-'))
  // Edge 會自己在背景抓元件更新，所以除了本機一律連不出去
  // 多接一條管子（--remote-debugging-pipe）只為了一件事：開它的人不管怎麼結束，管子一斷 Edge 就自己關掉，不會留在背景吃記憶體
  // 不留剛離開的舊頁、不預先開備用的行程、換頁時不重建整個框架、不載入內建的擴充功能：測試一直在開頁，每開一頁少用一半以上的處理器，記憶體也少很多
  const edge = spawn(EDGE, ['--headless=new', '--mute-audio', '--remote-debugging-port=0', '--remote-debugging-pipe', `--user-data-dir=${profile}`, '--no-first-run', '--disable-sync', '--disable-background-networking', '--disable-component-update',
    '--disable-features=BackForwardCache,SpareRendererForSitePerProcess,RenderDocument', '--disable-extensions', '--disable-component-extensions-with-background-pages',
    '--host-resolver-rules=MAP * ~NOTFOUND , EXCLUDE 127.0.0.1', 'about:blank'], { stdio: ['ignore', 'ignore', 'pipe', 'pipe', 'pipe'] })
  const url = await new Promise((ok, bad) => {
    let log = ''
    edge.stderr.on('data', d => { log += d; const m = log.match(/ws:\/\/\S+/); if (m) ok(m[0]) })
    edge.once('exit', () => bad(new Error('Edge 自己關掉了')))
    setTimeout(() => bad(new Error('Edge 沒有啟動')), 15000).unref()
  })
  async function close() {
    const gone = new Promise(r => edge.once('exit', r))
    const browser = await link(url).catch(() => null)
    browser ? browser('Browser.close').catch(() => {}) : edge.kill()
    await Promise.race([gone, new Promise(r => setTimeout(r, 3000))])
    edge.kill()
    await rm(profile, { recursive: true, force: true, maxRetries: 5, retryDelay: 300 }).catch(() => {})
  }
  return { url, pid: edge.pid, profile, close }
}

/** 連上去，回傳「送一個指令、等它回答」；它自己說的事交給 heard */
export async function link(url, heard = () => {}) {
  const ws = new WebSocket(url), waiting = new Map()
  let seq = 0
  await new Promise((ok, bad) => { ws.onopen = ok; ws.onerror = () => bad(new Error('連不上瀏覽器')) })
  ws.onmessage = e => {
    const m = JSON.parse(e.data), w = waiting.get(m.id)
    if (!m.id) return heard(m)
    waiting.delete(m.id)
    m.error ? w.bad(new Error(m.error.message)) : w.ok(m.result)
  }
  ws.onclose = () => { for (const w of waiting.values()) w.bad(new Error('瀏覽器斷線了')); waiting.clear() }
  const send = (method, params = {}) => new Promise((ok, bad) => { waiting.set(++seq, { ok, bad }); ws.send(JSON.stringify({ id: seq, method, params })) })
  send.close = () => ws.close()
  return send
}
