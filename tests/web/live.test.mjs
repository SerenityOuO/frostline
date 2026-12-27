// 對局頁的網頁測試：每一種狀態、底部那一列、小視窗的標題列、從搜尋跳過去、各種寬度、深淺主題與動畫
import { test, beforeEach } from 'node:test'
import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { ROOT, WIDTHS, read, view, saved, errors, js, until, open, click, type, press, push, tell, sent, size, calm, wait, hint, percent, squeezed, spot, hold, drop, tab, spread } from './edge.mjs'
import { STATES, RARE, ready, scores, show, want } from './states.mjs'

const ALL = { ...STATES, ...RARE }
const q = JSON.stringify
const text = selector => js(`[...document.querySelectorAll(${q(selector)})].find(e => e.checkVisibility())?.innerText.replace(/\\s+/g, ' ').trim() ?? null`)
const count = selector => js(`[...document.querySelectorAll(${q(selector)})].filter(e => e.checkVisibility()).length`)
const hash = () => js('location.hash')
// 網址先變，內容載入完才換上，body 上記的是真的換好的那一頁
const at = (path, what = path) => until(`location.hash === ${q(path)} && document.body.dataset.page === ${q('/' + path.slice(2).split('/')[0])}`, what)
const signed = v => `${v < 0 ? '−' : '+'}${percent(Math.abs(v)).slice(0, -1)}`

beforeEach(async () => { ready(); view.ratings = false; await size(1280, 860) })

for (const [kind, box] of [['小視窗', [460, 860]], ['大視窗', [1280, 860]]])
  for (const ratings of [false, true]) test(`${kind}：每一種狀態只出現那時候要看的東西${ratings ? '（隱藏分打開）' : ''}`, async () => {
    view.ratings = ratings
    await size(...box)
    await open('#/live', '.live')
    for (const name of Object.keys(ALL)) {
      const { title = null, cards = 0, seats = 0, people = 0 } = want(name)
      await show(name)
      assert.deepEqual({ title: title && await text('.live h1'), cards: await count('.deal-card'), seats: await count('#bench .seat'), people: await count('.who-is, .duel-row, #mates .seat') }, { title, cards, seats, people }, name)
      assert.doesNotMatch(await js(`document.querySelector('.live').innerText`), /null|undefined|NaN|\[object/, name)
    }
  })

test('遊戲開成全螢幕：標題下面說標籤看不到、怎麼改；改好了就收起來，窄的也不會擠破', async () => {
  for (const width of WIDTHS) {
    await size(width, 860)
    await open('#/live', '.live')
    await push({ phase: 'idle', covered: true })
    await until(`document.querySelector('.covered').checkVisibility()`, '提醒出現')
    assert.match(await text('.covered'), /全螢幕看不到海克斯標籤.*無邊框/)
    assert.equal(await js('document.documentElement.scrollWidth <= innerWidth'), true, `${width} 沒有擠破`)
    await push({ phase: 'idle', covered: false })
    await until(`!document.querySelector('.covered').checkVisibility()`, '改好了就收起來')
  }
})

test('畫面上只有名稱、評級、數字和能按的東西，不寫說明', async () => {
  // 使用者不要小字。出裝放不進商店是唯一會寫成一句話的
  const NAMES = 'h1, h2, h2 > a, strong, .hex-name, .who-name, .duel-name span, .tier, .seat-tier, .metal, .trial, .seg label, .lane b, .hex-cols span, .live-foot .credit, .missing, .kit-note, .lacks, .lacks b, .deal-card .fits, .foes span'
  const REST = `[...document.querySelectorAll('.live *')].filter(e => e.checkVisibility({ visibilityProperty: true }) && !e.matches(${q(NAMES)})).map(e => [...e.childNodes].filter(n => n.nodeType === 3).map(n => n.data).join('').trim()).filter(Boolean)`
  for (const width of [460, 1280]) {
    await size(width, 860)
    await open('#/live', '.live')
    for (const name of Object.keys(ALL)) {
      await show(name)
      assert.deepEqual((await js(REST)).filter(words => !/^(平均 )?[−+]?[\d.]+%?$|^[%—…]$/.test(words)), [], `${width} 寬「${name}」`)
      assert.doesNotMatch(await js(`document.querySelector('.live h1').textContent`), /[，。；：]/, '標題只有一句')
    }
  }
})

test('選海克斯的面板開著時只講那三張，標出最好的；關掉之後回到一般清單', async () => {
  const names = await read('aramkit/res-augments.json')
  const list = () => js(`[...document.querySelectorAll('#hexes .hex')].map(e => ({ id: Number(e.getAttribute('href').split('/').pop()), gain: e.querySelector('b.num').textContent, best: e.classList.contains('best') }))`)
  const { state } = STATES.選海克斯, { offers } = state.augments
  await open('#/live', '.live')
  await show('選海克斯')
  assert.deepEqual(await list(), offers.map(o => ({ id: o.id, gain: signed(o.gain), best: o.best })))
  assert.equal(await count('#hexes .seg'), 0, '只有三張，不用再挑稀有度')
  await push({ ...state, augments: { ...state.augments, offers: offers.map((o, i) => (i ? o : { ...o, tier: null, gain: null, best: false })) } })
  assert.deepEqual((await list()).map(h => h.id), offers.slice(1).map(o => o.id), '沒有資料的那張不列')

  await show('對局')
  for (const [nth, rarity] of [[1, 'prismatic'], [2, 'gold'], [3, 'silver']]) {
    await click(`#hexes .seg label:nth-of-type(${nth})`)
    const rows = await list(), gains = rows.map(h => Number(h.gain.replace('−', '-')))
    assert.ok(rows.length && rows.every(h => names[h.id].rarity === rarity && !h.best), rarity)
    assert.deepEqual(gains, [...gains].sort((a, b) => b - a), '由高到低')
  }
})

test('打完先講贏了還是輸了、這場加減幾分；紀錄還沒抓到、最後一筆是上一場時不亂講', async () => {
  view.ratings = true
  await open('#/live', '.live')
  await push(STATES.結束.state)
  for (const [last, title, moved] of [[{}, '贏了', '+38'], [{ championId: 81 }, '打完了', ''], [{ win: false }, '輸了', '−38'], [{ ago: 200 }, '打完了', ''], [{ gap: 0 }, '贏了', '']]) {
    view.give['rating/overview'] = scores(last)
    await tell('rating')   // 主程式抓到新紀錄時會說一聲
    await until(`document.querySelector('.live h1').textContent === ${q(title)}`, `${title}：${q(last)}`)
    assert.equal(await js(`document.querySelector('.rest-now span').textContent`), moved, q(last))
  }
})

test('隱藏分關著：選單、設定、搜尋、對局頁都找不到，網址直接打也只回到對局，也不去問', async () => {
  view.asked.length = 0
  for (const width of [460, 1280]) {
    await size(width, 860)
    await open('#/live', '.live')
    for (const name of Object.keys(ALL)) {
      await show(name)
      assert.doesNotMatch(await js('document.body.innerText'), /隱藏分|試算|±/, name)
    }
    assert.equal(await js(`document.querySelectorAll('a[href*="rating"]').length`), 0)
    await open('#/settings', '.set-row')
    assert.doesNotMatch(await js(`document.querySelector('.settings').textContent`), /隱藏分|閒時補資料|對戰紀錄|Alt\+/)
    await open('#/rating', '.live')
    await search('隱藏分')
    await wait(150)
    assert.equal(await js(`[...document.querySelectorAll('#q-list [role=option]')].filter(e => /隱藏分/.test(e.textContent)).length`), 0)
  }
  assert.deepEqual(view.asked.filter(a => a.startsWith('rating')), [])
})

test('每個人的隱藏分：點人看他的紀錄；隱藏名字的人不能點；檢驗沒過時改看勝率', async () => {
  view.ratings = true
  for (const [width, one, name, away, title] of [[460, '.who-is', '.who-name', '已隱藏', '隊友的最近勝率'], [1280, '.duel-row', '.duel-name > span', '已隱藏的玩家', '最近勝率']]) {
    await size(width, 860)
    view.give.live = STATES.三張卡.state
    await open('#/live', one)
    const hidden = `${one}:nth-of-type(4)`
    assert.equal(await text(`${hidden} ${name}`), away)
    assert.equal(await js(`document.querySelector(${q(hidden)}).getAttribute('aria-disabled')`), 'true')
    await click(hidden)
    await wait(80)
    assert.equal(await hash(), '#/live', '隱藏的玩家點了不會動')
    await show('隊友檢驗沒過')
    assert.equal(await text(`#crowd h2, .duel-box > header h2`), title)
    assert.match(await text(one), /75%/)
    assert.equal(await count('.crowd-line, .duel-row .dev'), 0, '沒有分數就不畫線')
    await show('三張卡')
    await click(`${one}:nth-of-type(2)`)
    await at('#/rating/p2', '他的紀錄')
    await until(`document.querySelector('.page h1')?.textContent.includes('半糖去冰')`, '他的名字')
  }
})

test('拉寬拉窄：一欄看頭像，兩欄看十人表，不會兩種一起出現', async () => {
  view.ratings = true
  await open('#/live', '.live')
  await show('對局')
  for (const [width, faces, rows] of [[1199, 10, 0], [1200, 0, 10], [460, 10, 0], [1280, 0, 10]]) {
    await size(width)
    await until(`[['.who-is', ${faces}], ['.duel-row', ${rows}]].every(([s, n]) => [...document.querySelectorAll(s)].filter(e => e.checkVisibility()).length === n)`, `${width} 寬：頭像 ${faces} 個、十人表 ${rows} 列`)
  }
})

test('小視窗的標題列就是選單；放大縮小會跟主程式說，也記得上次看的資料頁', async () => {
  const bar = () => js(`[...document.querySelectorAll('#titlebar > button, #titlebar > .win button')].filter(e => e.checkVisibility()).map(e => e.innerText.replace(/\\s+/g, ' ').trim() || e.getAttribute('aria-label'))`)
  const last = async () => (await sent()).at(-1)
  for (const [width, menu, buttons] of [[460, false, ['霜線，回到對局', '搜尋', '影片', '資料', '設定', '最小化', '收到系統匣']], [899, false, ['霜線，回到對局', '搜尋', '影片', '資料', '設定', '最小化', '收到系統匣']], [900, true, ['霜線，回到對局', '搜尋', '小視窗', '最小化', '放大或還原', '收到系統匣']]]) {
    await size(width)
    await open('#/live', '.live')
    assert.equal(await js(`document.querySelector('#nav').checkVisibility()`), menu, `${width} 寬的選單`)
    assert.deepEqual(await bar(), buttons, `${width} 寬`)
  }
  await size(460)
  await click('#titlebar [title^="展開"]')
  await until(`chrome.webview.sent.at(-1)?.data?.small === false`, '跟主程式說')
  assert.deepEqual(await last(), { type: 'size', data: { small: false } })
  assert.equal(await js(`document.querySelector('#outlet').classList.contains('sizing')`), true, '視窗換好之前，舊的那一頁先收起來')
  await at('#/', '總覽')
  await size(1280)
  await click('#nav a[href="#/augments"]')
  await at('#/augments')
  await click('#titlebar [title^="收成"]')
  await until(`chrome.webview.sent.at(-1)?.data?.small === true`, '跟主程式說')
  assert.deepEqual(await last(), { type: 'size', data: { small: true } })
  assert.equal(await js(`document.querySelector('#outlet').classList.contains('sizing')`), true, '視窗換好之前，舊的那一頁先收起來')
  await at('#/live')
  await until(`!document.querySelector('#outlet').classList.contains('sizing')`, '新的一頁放出來')
  await click('#titlebar [title^="收成"]')
  await until(`!document.querySelector('#outlet').classList.contains('sizing') && document.querySelector('.live').checkVisibility()`, '本來就在對局頁也要放回來')
  await size(460)
  await click('#titlebar .at-settings')
  await at('#/settings')
  await click('#titlebar .brand')
  await at('#/live', '點霜線回到對局')
  await click('#titlebar [title^="展開"]')
  await at('#/augments', '上次看的資料頁')
})

const SEARCHING = `!!document.querySelector('dialog.finder')?.open`, BACK = '.page .btn.quiet'
const rested = () => until('!document.getAnimations().length', '動畫播完')   // 換頁動畫播完之前，點什麼都點不到
async function search(words) {
  await rested()
  await click('.find')
  await until(SEARCHING, '搜尋打開')
  await type('#q', words)
  await press('Enter', 13)
}
const landed = key => until(`(() => { const e = document.querySelector('#set-${key}'), out = document.querySelector('#outlet').getBoundingClientRect(), r = e?.getBoundingClientRect(); return !!e && r.top >= out.top && r.bottom <= out.bottom && e.getAnimations().length > 0 })()`, `捲到 ${key} 並亮一下`)

test('從搜尋點功能：直接到那個開關並亮一下，返回是平常的上一層，不是搜尋', async () => {
  for (const width of [460, 1280]) {
    await size(width, 700)
    view.give.live = STATES.候補席.state
    await open('#/live', '#bench [href="#/champions/157"]', { motion: 'on' })
    await rested()
    await click('#bench [href="#/champions/157"]')
    await until(`!!document.querySelector('.champion')`, '英雄頁')
    await search('看哪些分段的統計')
    await at('#/settings')
    await landed('bracket')
    assert.equal(await js(`document.querySelector('.tabs [aria-selected=true]').innerText`), '資料', '換到那一類')
    assert.equal(await js(SEARCHING), false)
    assert.equal(await js('history.state.from'), null, '功能不帶「返回搜尋」')
    await search('自動接受對戰')   // 已經在設定頁，再找另一個
    await landed('autoAccept')
    assert.equal(await hash(), '#/settings')
    await js('history.back()')
    await until(`!!document.querySelector('.champion')`, '回到英雄頁')
    await wait(300)
    assert.equal(await js(SEARCHING), false, '不是回到搜尋')
    assert.equal(await text(BACK), '返回對局', '原本那頁的返回也沒有被搜尋改掉')
  }
})

test('從搜尋進設定之後，捲到別處改設定，畫面留在原地', async () => {
  await size(1240, 380)
  await open('#/live', '.live', { motion: 'on' })
  await search('自動接受對戰')
  await landed('autoAccept')
  await tab('data')
  const top = () => js(`Math.round(document.querySelector('#outlet').scrollTop)`)
  await js(`document.querySelector('#set-bracket').scrollIntoView({ block: 'center' })`)
  await wait(300)
  const before = await top()
  assert.ok(before > 0, '要先捲下去')
  await js(`(() => { const row = document.querySelector('#set-bracket'); row.dataset.old = 1; [...row.querySelectorAll('input')].find(i => !i.checked).click() })()`)
  await until(`!!document.querySelector('#set-bracket') && !document.querySelector('#set-bracket').dataset.old`, '整頁重畫')
  await wait(300)
  assert.equal(await top(), before)
})

for (const [how, leave] of [['返回鈕', () => click(BACK)], ['滑鼠側鍵', () => js('history.back()')]]) test(`從搜尋點內容，用${how}返回：搜尋還開著，打過的字也在`, async () => {
  for (const [width, words, path] of [[460, '犽宿', '#/champions/157'], [1280, '拔劍吧', '#/augments/1134']]) {
    await size(width, 860)
    await open('#/live', '.live')
    await search(words)
    await at(path)
    assert.equal(await text(BACK), '返回搜尋')
    await leave()
    await until(SEARCHING, '回到搜尋')
    assert.equal(await js(`document.querySelector('#q').value`), words)
    assert.equal(await hash(), '#/live')
  }
})

test('搜尋裡每一個設定，設定頁都找得到那一項', async () => {
  view.ratings = true   // 名單是從原始檔讀的，全部打開才對得上
  const keys = [...(await readFile(join(ROOT, 'web/js/ui/search.js'), 'utf8')).matchAll(/'\/settings', '[^']*', '(\w+)'\]/g)].map(m => m[1])
  assert.ok(keys.length > 12, `只讀到 ${keys.length} 個`)
  view.give.broadcast = { running: false, sounds: [] }
  await open('#/settings', '.set-row')
  const have = await js(`[...document.querySelectorAll('[id^="set-"]')].map(e => e.id.slice(4))`)
  assert.deepEqual(keys.filter(k => !have.includes(k)), [])
})

test('每一種狀態從 360 寬到大螢幕都不擠破', async () => {
  const bad = []
  await spread(WIDTHS, async width => {
    await size(width, 860)
    await open('#/live', '.live')
    for (const name of Object.keys(ALL)) { await show(name); for (const b of await squeezed()) bad.push(`${width} 寬「${name}」${b}`) }
  })
  assert.deepEqual(bad, [])
})

test('深色、淺色每一種狀態都不會出錯，字也看得清楚', async () => {
  // 字和底色至少差四倍。大圖上面的字、鏤空的金屬字、有自己底色的小標不算
  const FAINT = `(() => { const part = c => { c /= 255; return c <= .04045 ? c / 12.92 : ((c + .055) / 1.055) ** 2.4 }, light = c => { const [r, g, b] = c.match(/[\\d.]+/g).map(Number); return .2126 * part(r) + .7152 * part(g) + .0722 * part(b) }, ground = light(getComputedStyle(document.body).backgroundColor)
    return [...document.querySelectorAll('.live *')].filter(e => [...e.childNodes].some(n => n.nodeType === 3 && n.data.trim()) && e.checkVisibility() && !e.closest('.lead, .deal-card, .metal, .tier, .missing, .live.busy > .live-foot')).map(e => { const c = light(getComputedStyle(e).color); return [(Math.max(c, ground) + .05) / (Math.min(c, ground) + .05), e.className + '「' + e.textContent.slice(0, 12) + '」'] }).filter(([k]) => k < 4).map(([k, what]) => k.toFixed(1) + ' ' + what) })()`
  const grounds = []
  for (const theme of ['dark', 'light']) {
    await open('#/live', '.live', { theme })
    for (const name of Object.keys(ALL)) { await show(name); assert.deepEqual(await js(FAINT), [], `${theme}「${name}」`) }
    grounds.push(await js('getComputedStyle(document.body).backgroundColor'))
    assert.deepEqual(errors, [], theme)
  }
  assert.notEqual(...grounds)
})

test('換英雄、換卡片會動；系統或設定關掉動畫時一個都不動', async () => {
  const moves = name => js(`(() => { chrome.webview.emit('live', ${q(ALL[name].state)}); return document.getAnimations().filter(a => a.constructor === Animation).length })()`)
  await open('#/live', '.live', { motion: 'on' })
  await push(STATES.待機.state)
  for (const name of ['三張卡', '候補席', '換成最好']) assert.ok(await moves(name) > 0, `「${name}」要會動`)
  try {
    for (const [reduce, motion] of [[true, 'on'], [false, 'off']]) {
      await calm(reduce)
      await open('#/live', '.live', { motion })
      await push(STATES.待機.state)
      for (const name of Object.keys(ALL)) assert.equal(await moves(name), 0, `「${name}」不可以動`)
      assert.equal(await js(`getComputedStyle(document.querySelector('.who-float') ?? document.querySelector('.seat-face')).transitionDuration`), '0s')
    }
  } finally { await calm(false) }
})

test('對局頁沒有自動接受的開關，只在設定和右下角選單', async () => {
  await size(460, 860)
  await open('#/live', '.live')
  assert.equal(await count('#outlet input[type=checkbox]'), 0)
  assert.equal(await js(`document.querySelector('#outlet').innerText.includes('自動接受')`), false)
  await open('#/settings', '#set-autoAccept input')
})

test('畫面上有 AramMeta 的數字就點得到它，沒有就不放', async () => {
  await size(460, 860)
  await open('#/live', '.live')
  await click('.live-foot .credit')
  assert.equal(await text('.live-foot .credit'), 'Data: AramMeta')
  assert.deepEqual((await sent()).filter(m => m.type === 'open').at(-1), { type: 'open', data: { url: 'https://arammeta.com/?ref=frostline' } })
  const all = await read('ui/avg_champions.json')
  view.give['avg/champions'] = { champions: all.champions.map(c => ({ ...c, sites: { aramkit: c.sites.aramkit } })) }
  await open('#/live', '.live')
  assert.equal(await count('.live-foot a'), 0)
})

test('配隊友和對面的傷害也是 AramMeta 的資料：平均裡沒有它的時候，畫面上有這些才放出處', async () => {
  const all = await read('ui/avg_champions.json')
  view.give['avg/champions'] = { champions: all.champions.map(c => ({ ...c, sites: { aramkit: c.sites.aramkit } })) }
  await open('#/live', '.live')
  const without = edit => { const s = structuredClone(STATES.對局.state); edit(s); return s }
  for (const [name, state, want] of [['候補席', STATES.候補席.state, 0], ['候補席有最配的', RARE.候補席有最配的.state, 1], ['手上就最配', RARE.手上就最配.state, 1], ['卡片裡有最配的', RARE.卡片裡有最配的.state, 1],
    ['只有隊友該換', { ...STATES.候補席.state, teams: RARE.候補席有最配的.state.teams }, 1], ['對面的傷害', STATES.對局.state, 1], ['沒有對面的傷害', without(s => { s.foes = null }), 0]]) {
    await push(state)
    assert.equal(await count('.live-foot .credit'), want, name)
  }
})

test('出裝旁邊標對面打哪一種傷害：偏的那邊才亮，很平均時兩邊都不亮；不知道就不出現；指著看得到說明', async () => {
  const LOOK = `(() => { const e = document.querySelector('.foes'), ink = b => getComputedStyle(b).fontWeight === '600', [l, r] = e.querySelectorAll('b'); return e.checkVisibility() ? [l.textContent, ink(l), r.textContent, ink(r), e.getAttribute('aria-label')] : null })()`
  for (const width of [460, 1280]) {
    await size(width, 860)
    await open('#/live', '.live')
    for (const [name, want] of [['對局', ['52%', false, '48%', false, '對面的傷害：物理 52%，魔法 48%']], ['對面打魔法', ['17%', false, '83%', true, '對面的傷害：物理 17%，魔法 83%']], ['對面打物理', ['83%', true, '17%', false, '對面的傷害：物理 83%，魔法 17%']]]) {
      await show(name)
      await wait(50)   // 粗細是用漸變換的，關掉動畫時也要一瞬間
      assert.deepEqual(await js(LOOK), want, `${width} 寬「${name}」`)
    }
    await push({ ...STATES.對局.state, foes: null })
    assert.equal(await js(LOOK), null, '不知道對面是誰、設定關掉')
    await show('對面打魔法')
    assert.match(await hint('.foes'), /防禦裝會換成擋得住的，勝率不變/)
  }
})

test('因為對面才換上的裝備，角落標出它擋的那一種；沒換的不標，對面變了跟著換', async () => {
  const MARKS = `[...document.querySelectorAll('.lane.now .kit-way .ico')].filter(e => e.querySelector('.guard')).map(e => [e.getAttribute('aria-label'), e.querySelector('.guard img').getAttribute('src').split('/').pop().split('-')[0]])`
  for (const width of [460, 1280]) {
    await size(width, 860)
    await open('#/live', '.live')
    await show('對局')
    assert.deepEqual(await js(MARKS), [], '很平均，沒有換')
    await show('對面打魔法')
    assert.deepEqual(await js(MARKS), [['水星之靴，因為對面魔法多才換的', 'scalemr'], ['魔提斯深淵，因為對面魔法多才換的', 'scalemr']])
    await show('對面打物理')
    assert.deepEqual(await js(MARKS), [['鍍板鋼蓋，因為對面物理多才換的', 'scalearmor'], ['蘭頓之兆，因為對面物理多才換的', 'scalearmor']])
    assert.equal(await js(`[...document.querySelectorAll('.guard')].filter(e => e.checkVisibility()).length`), 2, '沒有多出來的')
    assert.equal(await js(`document.querySelector('.lane.now .num').textContent`), percent(STATES.對局.state.ways[0].rate).slice(0, -1), '那一派的勝率不變')
    await show('對局')
    assert.deepEqual(await js(MARKS), [], '換回平常那一套')
  }
})

test('點分數標題到隱藏分頁，點「這版最強的」到英雄排行，返回都回到對局', async () => {
  view.ratings = true
  for (const width of [460, 1280]) for (const [spot, path] of [['#rest h2 a', '#/rating'], ['#tops h2 a', '#/champions']]) {
    await size(width, 860)
    await open('#/live', spot)
    await show('待機')
    await click(spot)
    await at(path)
    await js('history.back()')
    await at('#/live')
  }
})

test('圖片全都拿不到時，畫面上一張破圖都沒有', async () => {
  view.pictures = false
  try {
    for (const [path, ready] of [['#/live', '.live'], ['#/champions/157', '.champion'], ['#/items', '.page img']]) {
      await size(1280)
      await open(path, ready)
      if (path === '#/live') await show('對局')
      await until(`[...document.images].filter(i => i.complete).length > 3`, `${path} 的圖`)
      await wait(300)
      assert.equal(await js(`[...document.images].filter(i => i.complete && !i.naturalWidth).length`), 0, path)
    }
  } finally { view.pictures = true }
})

test('整輪下來頁面沒有出錯', () => assert.deepEqual(errors, []))

test('換頁還在動的時候按下去也算：不用等它動完；放開時剛好動完也不會漏掉；拖到別的地方才放開的不算', async () => {
  await size(460)
  await open('#/live', '.live', { motion: 'on' })
  await rested()
  await js(`document.head.insertAdjacentHTML('beforeend', '<style>:root::view-transition-group(*), :root::view-transition-old(*), :root::view-transition-new(*) { animation-duration: 6s !important }</style>')`)
  const gear = await spot('#titlebar .at-settings'), brand = await spot('#titlebar .brand'), moving = () => until('document.getAnimations().length', '換頁在動')
  await click('#titlebar .at-settings'); await at('#/settings'); await moving()
  await click('#titlebar .brand')
  await at('#/live', '整下都在動的時候'); await moving()
  await hold(gear, gear); await rested(); await drop(gear)
  await at('#/settings', '按下去時在動，放開時已經動完'); await moving()
  const away = { x: brand.x + 40, y: brand.y + 300 }
  await hold(away, brand); await drop(brand); await wait(300)
  await at('#/settings', '從別的地方拖過來才放開')
})

test('換頁不等慢的資料：回對局頁先用上次的平均，設定頁先畫上次的聲音清單；換大小不走換頁的動畫', async () => {
  await size(460)
  view.give.broadcast = { running: false, sounds: [] }
  await open('#/live', '.live', { motion: 'on' })
  await click('#titlebar .at-settings')
  await at('#/settings')
  // 之後這幾個一直不回答
  await js(`{ const old = fetch; window.fetch = (u, o) => /avg|broadcast|sounds/.test(u) ? new Promise(() => {}) : old(u, o); window.moves = 0; const vt = document.startViewTransition; document.startViewTransition = function (f) { moves++; return vt.call(this, f) } } void 0`)
  await click('#titlebar .brand')
  await until(`!!document.querySelector('.live')`, '對局頁')
  await click('#titlebar .at-settings')
  await until(`!!document.querySelector('.settings')`, '設定頁')
  await until(`!('plain' in document.documentElement.dataset)`, '動完有收乾淨')
  await size(1280)
  const before = await js('moves')
  await click('#titlebar [title^="收成"]')
  await until(`!!document.querySelector('.live') && !document.querySelector('.sizing')`, '收成小視窗')
  assert.equal(await js('moves'), before)
})

test('標題列空白的地方：拖了才說要拖，按兩下、按右鍵也會說；按在按鈕上的不算', async () => {
  await size(1280)
  await open('#/live', '.live')
  const said = () => js(`chrome.webview.sent.map(m => m.type).filter(t => ['drag', 'twice', 'menu'].includes(t)).join()`)
  const gap = await spot('#titlebar .grow'), button = await spot('#titlebar .find'), far = p => ({ x: p.x + 40, y: p.y + 30 })
  await hold(gap, { x: gap.x + 1, y: gap.y }); await drop(gap)
  assert.equal(await said(), '', '只是點一下')
  await hold(button, far(button)); await drop(far(button))
  assert.equal(await said(), '', '從按鈕上開始的不算')
  await hold(gap, far(gap)); await drop(far(gap))
  assert.equal(await said(), 'drag', '一次拖只說一次')
  await js(`for (const type of ['dblclick', 'contextmenu']) for (const at of ['.grow', '.find']) document.querySelector('#titlebar ' + at).dispatchEvent(new MouseEvent(type, { bubbles: true, cancelable: true }))`)
  assert.equal(await said(), 'drag,twice,menu')
})
