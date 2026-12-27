// 資料頁與三站平均的網頁測試
import { hint } from './edge.mjs'
import { test } from 'node:test'
import assert from 'node:assert/strict'
import { WIDTHS, read, view, errors, js, until, wait, watch, open, click, type, push, percent, fits } from './edge.mjs'

const ids = selector => js(`[...document.querySelectorAll(${JSON.stringify(selector)})].map(e => Number(e.getAttribute('href').split('/').pop()))`)
const text = selector => js(`document.querySelector(${JSON.stringify(selector)})?.innerText.replace(/\\s+/g, ' ').trim() ?? null`)
const row = name => js(`[...[...document.querySelectorAll('.rt-row')].find(e => e.innerText.includes(${JSON.stringify(name)}))?.querySelectorAll('.num') ?? []].map(e => e.textContent)`)
const china = ({ sites: { aramkit: a, aramhex: b } }, key = 'winRate') => (a[key] * a.games + (b ? b[key] * b.games : 0)) / (a.games + (b?.games ?? 0))
const bare = v => percent(v).slice(0, -1)   // 數字方塊和排行表不寫 %
const signed = v => `${v < 0 ? '−' : '+'}${bare(Math.abs(v))}`

test('總覽：平均、國服、台服各照自己的數字排榜；看得到台服數字時，出處一直點得到', async () => {
  const rows = (await read('ui/avg_champions.json')).champions
  const top = (rate, games) => rows.filter(r => games(r) >= 3000 && rate(r) != null).sort((a, b) => rate(b) - rate(a)).slice(0, 5).map(r => r.id)
  view.live = 'live'
  await open('#/', '.mini')
  assert.deepEqual(await ids('.mini-list:first-child .mini'), top(r => r.winRate, r => r.samples))
  for (const [view, want] of [['台服', top(r => r.sites.arammeta?.winRate, r => r.sites.arammeta?.games ?? 0)], ['國服', top(r => china(r), r => r.samples)]]) {
    await click(`[aria-label="哪裡的數字"] label:nth-of-type(${['平均', '國服', '台服'].indexOf(view) + 1})`)
    await until(`[...document.querySelectorAll('.mini-list:first-child .mini')].map(e => e.getAttribute('href').split('/').pop()).join() === '${want.join()}'`, `換成${view}`)
    assert.equal(await text('.page-foot .credit'), 'Data: AramMeta', `${view}：提示框裡有台服的數字，出處要點得到`)
  }
})

test('有台服數字的每一頁，出處都在最下面；標題和數字旁邊沒有，不會像是可以切的東西', async () => {
  for (const [path, to] of [['#/', ''], ['#/champions', ''], ['#/augments', ''], ['#/champions/157', 'champion/157'], ['#/augments/1134', '']]) {
    await open(path, '.page-foot')
    const [count, last, href] = await js(`(e => [e.length, e[0]?.closest('.page').lastElementChild.contains(e[0]) && !e[0].closest('.page-head, .fact, section'), e[0]?.href ?? ''])(document.querySelectorAll('.page .credit'))`)
    assert.deepEqual([count, last, href], [1, true, `https://arammeta.com/${to}?ref=frostline`], path)
  }
})

test('英雄排行：主要勝率是平均，國服、台服分開列；沒有的那一站留白', async () => {
  const rows = (await read('ui/avg_champions.json')).champions, names = await read('aramkit/res-champions.json')
  await open('#/champions', '.rt-row')
  const heads = await js(`[...document.querySelectorAll('.rt-sort')].map(e => e.textContent)`)
  assert.ok(heads.includes('國服') && heads.includes('台服'), heads.join('、'))
  const one = rows[0], cells = await row(names[one.id].name)
  assert.equal(cells[0], '1')
  for (const v of [one.winRate, china(one), one.sites.arammeta.winRate]) assert.ok(cells.includes(bare(v)), `${bare(v)} 不在 ${cells}`)
  const alone = rows.filter(r => !r.sites.arammeta)
  assert.equal(alone.length, 1, '範例裡要有一位台服沒資料的英雄')
  await type('input[type=search]', names[alone[0].id].name)
  await until(`document.querySelectorAll('.rt-row').length === 1`, '只剩台服沒資料的那一位')
  const left = await row(names[alone[0].id].name)
  assert.ok(left.includes(bare(china(alone[0]))) && left.includes('—'), left.join('、'))
  assert.doesNotMatch(await text('.rt'), /null|undefined|NaN/)
})

test('英雄的職業照大亂鬥的玩法：挑射手沒有逆命、提摩，挑輔助沒有布蘭德，挑法師沒有索拉卡；沒列在校正表的照來源', async () => {
  const names = await read('aramkit/res-champions.json'), ranked = new Set((await read('ui/avg_champions.json')).champions.map(r => r.id))
  const { fixRoles } = await import('../../web/js/core/roles.js')
  const known = new Set(Object.keys(await read('aramkit/res-roles.json'))), fixed = fixRoles(structuredClone(names))
  for (const [id, c] of Object.entries(fixed)) assert.ok(c.roles.length && new Set(c.roles).size === c.roles.length && c.roles.every(r => known.has(r)), `${id} ${c.name}：${c.roles}`)
  assert.deepEqual(fixRoles({ 99999: { roles: ['Tank'] } }), { 99999: { roles: ['Tank'] } }, '新英雄照來源')
  await open('#/', '.mini')
  for (const [name, role, yes, no] of [['射手', 'Marksman', [22, 51, 202], [4, 17, 268]], ['輔助', 'Support', [16, 412, 497], [63, 99, 101]], ['法師', 'Mage', [4, 17, 63], [16, 350, 267]], ['坦克', 'Tank', [32, 50, 86], [2, 5, 120]], ['刺客', 'Assassin', [238, 121], [157, 18, 236]], ['鬥士', 'Fighter', [157, 5, 86], [105]]]) {
    await click(`[aria-label="職業"] input[value=${role}] + label`)
    const lit = (await js(`[...document.querySelectorAll('.page.home a[aria-label*="勝率"]:not(.dim)')].map(e => Number(e.getAttribute('href').split('/').pop()))`)).sort((a, b) => a - b)
    assert.deepEqual(lit, Object.keys(fixed).map(Number).filter(id => ranked.has(id) && fixed[id].roles.includes(role)), name)
    for (const id of yes) assert.ok(lit.includes(id), `${name}要有${names[id].name}`)
    for (const id of no) assert.ok(!lit.includes(id), `${name}不該有${names[id].name}`)
  }
})

test('英雄頁：主要勝率是平均，各站自己的數字也列出來；用全部英雄估的要用找的才看得到', async () => {
  const one = await read('ui/avg_champion_157.json'), names = await read('aramkit/res-augments.json')
  await open('#/champions/157', '.fact')
  assert.equal(await text('.fact.main b'), bare(one.winRate))
  const facts = await text('.facts')
  for (const [name, rate] of [['國服', china(one)], ['台服', one.sites.arammeta.winRate]])
    assert.ok(facts.includes(`${name} ${bare(rate)}`), `${name}：${facts}`)
  const best = one.augments.all[0], rare = one.augments.all.find(a => a.general)
  const cells = await js(`[...document.querySelector('#augments .rt-row').querySelectorAll('.num')].map(e => e.textContent)`)
  assert.ok((await text('#augments .rt-row')).includes(names[best.id].name))
  for (const v of [best.gain, china(best, 'gain'), best.sites.arammeta.gain]) assert.ok(cells.includes(signed(v)), `${signed(v)} 不在 ${cells}`)
  assert.ok(!(await text('#augments .rt')).includes(names[rare.id].name), '平常不列')
  await type('#augments input[type=search]', names[rare.id].name)
  await until(`document.querySelectorAll('#augments .rt-row').length === 1`, '只剩找的那一個')
  assert.match(await text('#augments .rt-row'), /用全部英雄估的/)
})

test('英雄頁的流派：推的那一派排最前面、打開就是它，和對局頁一樣；沒推的照來源的順序接在後面', async () => {
  const file = 'ak/data/16.24-20261220-90cf685f75ee/stats/all/champion-details/157.json', details = await read('aramkit/high-champion-details-157.json')
  const tabs = () => js(`[...document.querySelectorAll('#build [aria-label="流派"] label')].map(e => e.textContent.split(' ')[0] + (e.previousElementSibling.checked ? '*' : ''))`)
  await open('#/champions/157', '#build .stop')
  assert.deepEqual(await tabs(), ['暴擊*', '戰士', '特效'], '來源排第一的就是該推的')
  const [, fighter, hit] = details.builds.filtered.archetypes
  fighter.profiles[0].winRate = .7
  details.builds.filtered.archetypes = [details.builds.filtered.archetypes[0], hit, fighter]
  view.give = { [file]: details }
  try {
    await open('#/champions/157', '#build .stop')
    assert.deepEqual(await tabs(), ['戰士*', '暴擊', '特效'], '戰士勝率最高，排到最前面')
    await click('#build [aria-label="統計口徑"] label:last-of-type')
    await until(`document.querySelector('#build [aria-label="統計口徑"] input:last-of-type').checked`, '換成含海克斯聯動')
    assert.deepEqual(await tabs(), ['戰士*', '暴擊', '特效'], '換一種算法，順序不變')
  } finally { view.give = {} }
})

test('設定頁：每一站的版本、有沒有算進平均、沒算的原因；兩站的出處都點得到', async () => {
  await open('#/settings', '.sites')
  const cells = await js(`[...document.querySelectorAll('.sites tbody tr')].map(r => [...r.children].map(c => c.innerText.trim()))`)
  assert.deepEqual(cells.map(c => [c[0], c[1], c[2], c[5]]), [['ARAMKit', '國服', '16.24', '有'], ['AramHex', '國服', '16.24', '有'], ['AramMeta', '台服', '16.23', '版本不同，沒算']])
  assert.equal(cells[2][3], '—', '沒有日期')
  assert.equal(await js(`document.querySelector('.fold:has(.sources)').open`), false, '來源與聲明平常收著')
  await click('.fold:has(.sources) > summary')
  assert.match(await text('.sources'), /你的英雄聯盟是 16\.24 版/)
  assert.match(await text('.sources'), /CC BY-NC 4\.0/)
  assert.ok(await js(`[...document.querySelectorAll('.sources a')].some(a => a.textContent === 'Data: AramMeta' && a.href.includes('?ref=frostline'))`))
})

test('更新數據：按了就去看一次，有變的那幾格換成新的；沒有新的、連不上、正在打，說的都不一樣；過一下按鈕回來', async () => {
  const { sources: old } = await read('ui/sources.json'), fresh = old.map((s, i) => i === 2 ? { ...s, version: '16.24', matches: 31000, used: true, reason: null } : s)
  const list = sources => ({ bracket: 'all', updating: false, sources }), taiwan = () => js(`(c => [c[2].innerText, c[5].innerText])(document.querySelectorAll('.sites tbody tr:last-child td'))`)
  const STATUS = `document.querySelector('#set-renew [role="status"]')`
  try {
    for (const [answer, want, after] of [
      [{ ...list(fresh), asked: true, paused: false }, '更新好了', ['16.24', '有']],
      [{ ...list(old), asked: true, paused: false }, '已經是最新的', ['16.23', '版本不同，沒算']],
      [{ ...list(old), asked: false, paused: false }, '有網站連不上，晚點再試', ['16.23', '版本不同，沒算']],
      [{ ...list(old), asked: false, paused: true }, '打完會自己更新', ['16.23', '版本不同，沒算']],
      [null, '有網站連不上，晚點再試', ['16.23', '版本不同，沒算']]]) {
      view.give = { sources: list(old), 'sources/renew': answer }
      await open('#/settings', '#set-renew .btn')
      await watch()
      assert.deepEqual(await taiwan(), ['16.23', '版本不同，沒算'])
      await click('#set-renew .btn')
      await until(`${STATUS}.innerText === '${want}'`, want)
      assert.deepEqual([await js('asked'), await taiwan()], [[['sources/renew', {}]], after], want)
    }
    await wait(3000)
    await until(`!!${STATUS}.querySelector('.btn')`, '按鈕回來')

    view.give = { sources: list(old), 'sources/renew': { ...list(fresh), asked: true, paused: false } }
    await open('#/settings', '#set-renew .btn', { motion: 'on' })
    await click('#set-renew .btn')
    await until(`document.querySelector('.sites-box').matches('.busy') && document.getAnimations().some(a => a.animationName === 'sites-run')`, '白線掃過去')
    await until(`${STATUS}.innerText === '更新好了' && !document.querySelector('.sites-box').matches('.busy') && !document.getAnimations().some(a => a.playState === 'running')`, '停下來')

    view.give = { sources: list(old) }
    await open('#/settings', '#set-renew .btn')
    view.give = { sources: list(fresh) }
    await click('#set-bracket label:last-of-type')
    await until(`document.querySelector('.sites tbody tr:last-child td:nth-child(3)').innerText === '16.24'`, '換了分段，表格也換成那一份')
  } finally { view.give = {} }
})

test('搜尋「更新數據」：直接到那一列，返回是原本那一頁', async () => {
  await open('#/champions', '.rt-row')
  await click('.find')
  await until(`!!document.querySelector('.finder[open]')`, '打開搜尋')
  await type('#q', '更新數據')
  await until(`document.querySelector('.find-row span')?.textContent === '更新數據'`, '找得到')
  await click('.find-row')
  await until(`(() => { const r = document.querySelector('#set-renew')?.getBoundingClientRect(); return r && r.top >= 0 && r.top < innerHeight })()`, '跳到那一列')
  await js(`history.back()`)
  await until(`!!document.querySelector('.rt-row')`, '回到原本那一頁')
})

test('設定頁：有風險的功能標在名稱旁邊，滑過去才說原因；每一列平常只有名稱', async () => {
  await open('#/settings', '.set-row')
  const marks = await js(`[...document.querySelectorAll('.risk')].map(e => [e.closest('.set-row').id.slice(4), e.textContent])`)
  assert.deepEqual(marks, [['autoAccept', '中風險'], ['overlayAugments', '中風險'], ['foeDamage', '中風險']])
  assert.equal(await js(`document.querySelectorAll('.set-row p').length`), 0, '列裡沒有說明小字')
  assert.match(await hint('#set-autoAccept .risk'), /可能停權/)
  assert.match(await hint('#set-autoAccept strong'), /代替你按/)
})

test('問不到各站狀況時，設定頁其他部分照常', async () => {
  view.give = { sources: null, about: null }
  try {
    await open('#/settings', '.set-row')
    assert.equal(await js(`document.querySelectorAll('.sites').length`), 0)
    assert.doesNotMatch(await text('.page'), /null|undefined|NaN/)
  } finally { view.give = {} }
})

test('遊戲和資料差一版時，標在設定的「看哪個版本的統計」旁邊；平常、自己挑舊版本看時都沒有', async () => {
  const live = await read('ui/live.json'), marks = () => js(`[...document.querySelectorAll('#set-version .behind')].map(e => e.innerText)`)
  try {
    for (const [gameVersion, want, change] of [['16.24', []], [null, []], ['16.25', ['遊戲已經是 16.25 版，資料還是 16.24 版']], ['16.9', ['資料已經是 16.24 版，遊戲還是 16.9 版']], ['16.25', [], { version: '16.23' }]]) {
      view.give = { live: { ...live, gameVersion } }
      await open('#/settings', '#set-version', change)
      assert.deepEqual(await marks(), want, `遊戲 ${gameVersion}，看 ${change?.version ?? '最新'}`)
    }
  } finally { view.give = {} }
})

test('最上面只留搜尋和視窗的按鈕，不寫版本和分段', async () => {
  for (const path of ['#/live', '#/champions', '#/settings']) {
    await open(path, '.page')
    assert.doesNotMatch(await js(`document.querySelector('#titlebar').innerText`), /版|分段|英雄/, path)
    assert.equal(await js(`document.querySelectorAll('#titlebar input').length`), 0, path)
  }
})

// 157 的第幾次選都改成一張有資料、一張三站都沒有而且估得最高
async function guessing() {
  const one = await read('ui/avg_champion_157.json'), none = { aramkit: null, aramhex: null, arammeta: null }
  const [best, next] = one.augments.stages[1].filter(a => !a.general)
  const first = [{ ...best, tier: 'S', evidence: 2500 }, { ...next, evidence: 900 }]
  const second = [{ ...next, tier: 'S', gain: .2, samples: 0, evidence: 0, sites: none }, { ...best, tier: 'D', gain: -.01, evidence: 2500 }]
  one.augments = { all: first, stages: { 1: first, 2: second, 3: second, 4: second } }
  return { one: { sources: (await read('ui/sources.json')).sources, ...one }, best, next }
}
const nth = n => click(`#augments [aria-label="第幾次選"] label:nth-of-type(${n + 1})`)

test('英雄頁換「第幾次選」：評級跟著換；三站都沒有的不列，用找的才看得到，而且講明是估的', async () => {
  const names = await read('aramkit/res-augments.json'), { one, best, next } = await guessing()
  view.give = { 'avg/champion/157': one }
  try {
    await open('#/champions/157', '#augments .rt-row')
    await nth(1)
    const icon = `window.icon = [...document.querySelectorAll('#augments .rt-row')].find(e => e.innerText.includes(${JSON.stringify(names[best.id].name)})).querySelector('img')`
    await js(`(${icon}, true)`)
    assert.match(await text('#augments .rt-row .tier'), /^夯$/)
    await nth(2)
    await until(`document.querySelectorAll('#augments .rt-row').length === 1`, '只剩有資料的那一張')
    assert.ok((await text('#augments .rt-row')).includes(names[best.id].name))
    assert.equal(await text('#augments .rt-row .tier'), '拉完了', '評級要換成第 2 次的')
    assert.ok(await js(`icon === document.querySelector('#augments .rt-row img')`), '圖示沒變就不換掉，換頁動畫要用')
    await type('#augments input[type=search]', names[next.id].name)
    await until(`document.querySelector('#augments .rt-row')?.innerText.includes(${JSON.stringify(names[next.id].name)})`, '找得到')
    assert.match(await text('#augments .rt-row'), /用不分次的估的/)
    await nth(1)
    await until(`!document.querySelector('#augments .rt-row').innerText.includes('估的')`, '第 1 次有自己的資料，「估的」要拿掉')
  } finally { view.give = {} }
})

test('海克斯頁換「第幾次選」：評級跟著換', async () => {
  const lists = await read('ui/avg_augments.json'), names = await read('aramkit/res-augments.json')
  const tiers = stage => Object.fromEntries(lists.stages[stage].map(r => [names[r.id].name, r.tier])), words = { S: '夯', A: '頂級', B: '人上人', C: 'NPC', D: '拉完了' }
  await open('#/augments', '.rt-row')
  for (const stage of ['1', '4']) {
    await click(`[aria-label="第幾次選"] label:nth-of-type(${+stage + 1})`)
    await until(`document.querySelector('.rt-row .label > span').textContent === ${JSON.stringify(names[lists.stages[stage][0].id].name)}`, `第 ${stage} 次的第一名`)
    const shown = await js(`[...document.querySelectorAll('.rt-row')].map(e => [e.querySelector('.label > span').textContent, e.querySelector('.tier').textContent])`)
    const want = tiers(stage)
    assert.ok(shown.length > 20)
    for (const [name, tier] of shown) assert.equal(tier, words[want[name]], `第 ${stage} 次的 ${name}`)
  }
})

test('橫鬚照份量畫，不是三站場數直接相加；估出來的沒有份量，橫鬚拉滿', async () => {
  const { one, next } = await guessing(), names = await read('aramkit/res-augments.json')
  const row = one.augments.all[0]
  Object.assign(row, { gain: 0, samples: 1e6 })
  view.give = { 'avg/champion/157': one }
  try {
    await open('#/champions/157', '#augments .rt-row')
    const wide = async () => { const [e, label] = await js(`(p => [Number(p.style.getPropertyValue('--e')), p.getAttribute('aria-label')])(document.querySelector('#augments .rt-row .dev'))`); return [e, Number(label.match(/正負 ([\d.]+)%/)[1])] }
    const p = one.winRate
    await type('#augments input[type=search]', names[row.id].name)
    await until(`document.querySelectorAll('#augments .rt-row').length === 1`, '只剩這一張')
    assert.equal((await wide())[1], +(196 * Math.sqrt(p * (1 - p) / 2500)).toFixed(1))
    await open('#/champions/157', '#augments .rt-row')
    await nth(2)
    await type('#augments input[type=search]', names[next.id].name)
    await until(`document.querySelector('#augments .rt-row')?.innerText.includes('估的')`, '估的那一張')
    assert.deepEqual(await wide(), [1, 100])
  } finally { view.give = {} }
})

test('ARAMKit 的檔拿不到：平均照樣顯示，只少了選取率、藍紅方和出裝，不會整頁壞', async () => {
  const kit = 'ak/data/16.24-20261220-90cf685f75ee/stats/all/', res = 'ak/resources/16.24-19bc5a6bb36d/zh-TW/resources/'
  const gone = [...['champion-rankings', 'augment-rankings', 'champion-details/157', 'champion-performance-averages'].map(f => kit + f), ...['items', 'champion-skills', 'summoner-spells', 'archetypes'].map(f => res + f)]
  view.give = Object.fromEntries(gone.map(f => [`${f}.json`, null]))
  try {
    for (const [path, ready] of [['#/', '.mini'], ['#/champions', '.rt-row'], ['#/augments', '.rt-row'], ['#/champions/157', '#augments .rt-row']]) {
      await open(path, ready)
      assert.doesNotMatch(await text('.page'), /null|undefined|NaN|沒有載入|選取率|藍方/, path)
    }
    const one = await read('ui/avg_champion_157.json')
    assert.equal(await text('.fact.main b'), bare(one.winRate))
    assert.match(await text('#build'), /出裝和技能的資料現在拿不到/)
    assert.deepEqual(await js(`[...document.querySelectorAll('.block')].map(e => e.id)`), ['build', 'augments'])
  } finally { view.give = {} }
  await open('#/champions', '.rt-row')
  assert.match(await text('.rt-head'), /選取率 藍方 紅方/, '平常要有')
})

test('完全沒有資料又連不上：講清楚，連上後按一下就好', async () => {
  view.give = { 'ak/data/versions.json': null, live: { ...await read('ui/live.json'), phase: 'idle' } }
  try {
    await open('#/champions', '.page.empty .btn')
    assert.match(await text('.page'), /還沒有統計資料，現在又連不上資料網站/)
    await click('.page.empty .btn')
    await until(`document.querySelector('.page.empty .btn')?.disabled === false`, '還是連不上，可以再按')
  } finally { view.give = {} }
  await click('.page.empty .btn')
  await until(`!!document.querySelector('.rt-row')`, '連上了')
})

test('對局中第一次打開：說明是因為在打，不怪網路；打完自己載入，不用按', async () => {
  const live = await read('ui/live_cards.json')
  try {
    for (const phase of ['loading', 'game']) {
      view.give = { 'ak/data/versions.json': null, live: { ...live, phase } }
      await open('#/champions', '.page.empty')
      assert.match(await text('.page'), /對局中不連網，等這場打完會自己載入/, phase)
      assert.doesNotMatch(await text('.page'), /連不上|網路連線|再試/, phase)
    }
  } finally { view.give = {} }
  await until(`!!document.querySelector('.rt-row')`, '打完自己載入')
})

for (const [touched, name] of [[false, '開著的頁面換一次新的'], [true, '已經動過的頁面不換，下次打開才是新的']]) test(`主程式抓到新資料：${name}`, async () => {
  const { sources } = await read('ui/sources.json'), old = (await read('ui/avg_champions.json')).champions, names = await read('aramkit/res-champions.json')
  const short = { bracket: 'all', updating: true, sources: sources.map((s, i) => i === 1 ? { ...s, version: null, matches: null, used: false, reason: 'missing' } : s) }
  const fewer = { sources: short.sources, champions: old.map(r => ({ ...r, winRate: r.winRate - .05, evidence: 1e4, sites: { ...r.sites, aramhex: null } })) }
  const fresh = async () => (await row(names[old[0].id].name)).includes(bare(old[0].winRate))
  const renewed = async what => { for (let i = 0; i < 200 && !(await fresh()); i++) await wait(50); assert.ok(await fresh(), what) }
  const asked = () => view.asked.filter(p => p === 'avg/champions').length
  try {
    view.give = { sources: short, 'avg/champions': fewer }
    await open('#/champions', '.rt-row')
    assert.ok(!(await fresh()), '先用手上的')
    const before = asked()
    if (touched) await click('[aria-label="職業"] label:nth-of-type(2)')
    view.give = {}
    if (touched) {
      await wait(6500)
      assert.equal(asked(), before, '挑好的職業不可以不見')
      await js(`location.hash = '#/augments'`)
      await until(`document.querySelector('h1').textContent === '海克斯'`, '換頁')
      await js(`location.hash = '#/champions'`)
    }
    await renewed(touched ? '再打開就是新的' : '自己換成新的')
    if (!touched) { const now = asked(); assert.equal(now, before + 1, '只換一次'); await wait(5500); assert.equal(asked(), now, '換完就不再換') }
  } finally { view.give = {} }
})

test('ARAMKit 出了新的一份：版本清單跟著換，選取率拿新的那一份', async () => {
  const versions = await read('aramkit/versions.json'), { sources } = await read('ui/sources.json')
  await open('#/settings', '.set-row')
  const [first, ...rest] = versions.versions
  versions.versions = [{ ...first, dataPath: 'data/16.24-20261222-aaaaaaaaaaaa', dataDate: '2026-12-22' }, ...rest]
  view.give = { 'ak/data/versions.json': versions, sources: { bracket: 'all', updating: false, sources: sources.map((s, i) => i ? s : { ...s, date: '2026-12-22' }) } }
  view.asked.length = 0
  try {
    await js(`location.hash = '#/champions'`)
    await until(`!!document.querySelector('.rt-row')`, '英雄排行')
    assert.ok(view.asked.includes('ak/data/16.24-20261222-aaaaaaaaaaaa/stats/all/champion-rankings.json'))
    assert.equal(view.asked.filter(p => p === 'ak/data/versions.json').length, 1, '不可以一直重問')
  } finally { view.give = {} }
})

test('連著改兩次設定：後改的後存，不會被先改的蓋掉', async () => {
  await open('#/champions', '.rt-row')
  const order = await js(`(async () => {
    const { set, avg } = await import('/js/core/data.js'), real = window.fetch, log = []
    window.fetch = async (url, o) => { if (o?.method === 'PUT') { if (!log.length) { log.push('先'); await new Promise(r => setTimeout(r, 300)); log.push('先存好') } else log.push('後') } else if (String(url).includes('avg/')) log.push('平均'); return real(url, o) }
    set({ idleFill: true }); set({ idleFill: false }); await avg('champions'); window.fetch = real; return log.join() })()`)
  assert.equal(order, '先,先存好,後,平均')
})

// 程式的視窗最窄就是 380
for (const [name, pages] of [['總覽、英雄', [['live', '#/', '.mini'], ['live', '#/champions', '.rt-row'], ['live', '#/champions/157', '.fact']]], ['海克斯、設定、隱藏分', [['live', '#/augments', '.rt-row'], ['live', '#/settings', '.sites'], ['live', '#/rating', '.page h2']]]])
  test(`最窄的視窗到大螢幕都不會擠破：${name}`, () => fits(pages, WIDTHS.filter(w => w >= 380)))

test('整輪下來頁面沒有出錯', () => assert.deepEqual(errors, []))
