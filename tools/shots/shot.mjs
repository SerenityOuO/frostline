// 用無畫面模式的 Edge（和正式版 WebView2 同一顆引擎）操作介面並截圖。
// 用法：node shot.mjs <步驟檔.json> <輸出資料夾>
// 步驟：{ width, height, scale, theme, steps: [{ go:'#/路徑' } | { wait:毫秒 } | { eval:'JS' } | { shot:'檔名', full:true } | { click:'選擇器' } | { hover:'選擇器' } | { scroll:像素 } | { type:'文字' } | { key:'Enter' }] }
import { spawn } from 'node:child_process'
import { mkdtemp, readFile, writeFile, mkdir, rm } from 'node:fs/promises'
import { existsSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'

const [, , planFile, outDir] = process.argv
const plan = JSON.parse(await readFile(planFile, 'utf8'))
const EDGE = ['C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', 'C:/Program Files/Microsoft/Edge/Application/msedge.exe'].find(existsSync)
const BASE = plan.base || 'http://127.0.0.1:5178/'
await mkdir(outDir, { recursive: true })
const profile = await mkdtemp(join(tmpdir(), 'frostline-shot-'))
const edge = spawn(EDGE, ['--headless=new', '--mute-audio', '--remote-debugging-port=0', `--user-data-dir=${profile}`, '--no-first-run', '--hide-scrollbars',
  // 只准連本機：不讓瀏覽器自己在背景抓更新，頁面不小心連外也會馬上看到錯誤
  '--disable-background-networking', '--disable-component-update', '--host-resolver-rules=MAP * ~NOTFOUND , EXCLUDE 127.0.0.1 , EXCLUDE localhost', 'about:blank'], { stdio: ['ignore', 'ignore', 'pipe'] })
const wsUrl = await new Promise((ok, bad) => {
  let log = ''
  edge.stderr.on('data', d => { log += d; const m = log.match(/ws:\/\/\S+/); if (m) ok(m[0]) })
  setTimeout(() => bad(new Error('Edge 沒有啟動')), 15000)
})
const port = new URL(wsUrl).port
const target = (await (await fetch(`http://127.0.0.1:${port}/json`)).json()).find(t => t.type === 'page')
const ws = new WebSocket(target.webSocketDebuggerUrl)
await new Promise(r => (ws.onopen = r))
let id = 0
const waiting = new Map(), logs = []
ws.onmessage = e => {
  const m = JSON.parse(e.data)
  if (m.id) { const w = waiting.get(m.id); waiting.delete(m.id); m.error ? w.bad(new Error(m.error.message)) : w.ok(m.result) }
  else if (m.method === 'Runtime.exceptionThrown') logs.push('例外：' + (m.params.exceptionDetails.exception?.description || m.params.exceptionDetails.text))
  else if (m.method === 'Runtime.consoleAPICalled' && ['error', 'warning'].includes(m.params.type)) logs.push(`${m.params.type}：` + m.params.args.map(a => a.value ?? a.description).join(' '))
  else if (m.method === 'Network.responseReceived' && m.params.response.status >= 400) logs.push(`${m.params.response.status}：${m.params.response.url}`)
}
const cdp = (method, params = {}) => new Promise((ok, bad) => { waiting.set(++id, { ok, bad }); ws.send(JSON.stringify({ id, method, params })) })
const wait = ms => new Promise(r => setTimeout(r, ms))
const js = async expression => {
  const r = await cdp('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true })
  if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description || r.exceptionDetails.text)
  return r.result.value
}
const center = async sel => {
  const p = await js(`(()=>{const e=document.querySelector(${JSON.stringify(sel)});if(!e)return null;e.scrollIntoView({block:'nearest'});const r=e.getBoundingClientRect();return {x:r.x+r.width/2,y:r.y+r.height/2}})()`)
  if (!p) throw new Error(`找不到 ${sel}`)
  return p
}
try {
  await Promise.all([cdp('Page.enable'), cdp('Runtime.enable'), cdp('Network.enable')])
  const size = { width: plan.width || 1240, height: plan.height || 860 }
  await cdp('Emulation.setDeviceMetricsOverride', { ...size, deviceScaleFactor: plan.scale || 1, mobile: false })
  await cdp('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-color-scheme', value: plan.theme || 'dark' }, ...(plan.reduced ? [{ name: 'prefers-reduced-motion', value: 'reduce' }] : [])] })
  await cdp('Page.navigate', { url: BASE + (plan.start || '#/') })
  await wait(plan.boot || 3500)
  for (const s of plan.steps) {
    try {
      if (s.go) { await js(`location.hash=${JSON.stringify(s.go)}`); await wait(s.wait ?? 1800) }
      else if (s.click) { const p = await center(s.click); for (const type of ['mousePressed', 'mouseReleased']) await cdp('Input.dispatchMouseEvent', { type, ...p, button: 'left', clickCount: 1 }); await wait(s.wait ?? 900) }
      else if (s.hover) { const p = await center(s.hover); await cdp('Input.dispatchMouseEvent', { type: 'mouseMoved', ...p }); await wait(s.wait ?? 600) }
      else if (s.scroll != null) { await js(`document.querySelector('#outlet').scrollTop=${s.scroll}`); await wait(s.wait ?? 500) }
      else if (s.type) { await cdp('Input.insertText', { text: s.type }); await wait(s.wait ?? 400) }
      else if (s.key) { for (const type of ['keyDown', 'keyUp']) await cdp('Input.dispatchKeyEvent', { type, key: s.key, code: s.code || s.key, windowsVirtualKeyCode: s.vk || { Enter: 13, Escape: 27, ArrowDown: 40, ArrowUp: 38, Tab: 9 }[s.key] || 0, modifiers: s.ctrl ? 2 : 0 }); await wait(s.wait ?? 400) }
      else if (s.eval) console.log(`eval → ${JSON.stringify(await js(s.eval))}`)
      else if (s.wait) await wait(s.wait)
      if (s.shot) {
        if (!/\.(png|jpg)$/.test(s.shot)) s.shot += '.png'
        const r = await cdp('Page.captureScreenshot', { format: s.shot.endsWith('.jpg') ? 'jpeg' : 'png', quality: s.shot.endsWith('.jpg') ? 88 : undefined })
        await writeFile(join(outDir, s.shot), Buffer.from(r.data, 'base64'))
        console.log(`截圖 ${s.shot}`)
      }
    } catch (e) { console.log(`步驟失敗 ${JSON.stringify(s)}：${e.message}`); process.exitCode = 1 }
  }
  console.log(logs.length ? `頁面訊息 ${logs.length} 則：\n` + [...new Set(logs)].slice(0, 20).join('\n') : '頁面沒有錯誤訊息')
} finally {
  await cdp('Browser.close').catch(() => {})
  ws.close(); edge.kill()
  await wait(500)
  await rm(profile, { recursive: true, force: true, maxRetries: 5, retryDelay: 300 }).catch(() => {})
}
