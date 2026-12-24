// 快捷鍵：Esc 回上一頁、Ctrl 加 + 放大
import { test } from 'node:test'
import assert from 'node:assert/strict'
import { errors, js, until, wait, size, open, click, type, press } from './edge.mjs'

const at = (path, what) => until(`location.hash.split('?')[0] === '#${path}'`, what ?? `到 ${path}`)
const esc = () => press('Escape', 27)
const ctrl = (key, code, number) => press(key, number, { code, modifiers: 2 })

test('Esc 是上一頁：從哪裡來就回哪裡；一打開就在裡面的，回它平常的上一層；到最上層就不動', async () => {
  await size(1240)
  await open('#/champions', '.rt-row')
  await click('.rt-row a, .rt-row')
  await until(`/^#\\/champions\\/\\d+/.test(location.hash)`, '到英雄頁')
  await esc()
  await at('/champions', '回到英雄排行')
  await open('#/augments', '.rt-row')
  await click('.rt-row a, .rt-row')
  await until(`/^#\\/augments\\/\\d+/.test(location.hash)`, '到海克斯頁')
  await js('location.reload()')
  await until(`document.querySelector('main h1, .outlet h1')?.textContent`, '重新整理')
  await esc()
  await at('/augments', '回到海克斯排行')
  for (const up of ['/', '/live']) { await esc(); await at(up, `再往上是 ${up}`) }
  await esc()
  await wait(300)
  assert.equal(await js('location.hash'), '#/live', '到最上層就不動')
})

test('Esc：有東西開著先關那個，在打字先清掉字，都不會順便回上一頁', async () => {
  await open('#/champions', '.rt-row')
  await click('#titlebar .find')
  await until(`document.querySelector('dialog.finder[open]')`, '打開搜尋')
  await esc()
  await until(`!document.querySelector('dialog.finder[open]')`, '關掉搜尋')
  await wait(300)
  await at('/champions', '還在原本那頁')
  const box = '.outlet input[type="search"], .outlet .field input'
  await type(box, '寒冰')
  await esc()
  assert.equal(await js(`document.querySelector(${JSON.stringify(box)}).value`), '', '字清掉了')
  await until(`document.querySelectorAll('.rt-row').length > 5`, '清掉字，排行回來')
  await at('/champions', '還在原本那頁')
  await esc()
  assert.equal(await js(`document.activeElement === document.querySelector(${JSON.stringify(box)})`), false, '沒有字就離開輸入框')
  await at('/champions', '還在原本那頁')
})

test('Ctrl 加 + 放大、加 − 縮小、加 0 還原，和設定裡的「大小」是同一個；數字鍵盤也可以；放到最大就停', async () => {
  await open('#/settings', '#set-zoom')
  const shown = () => js(`document.querySelector('#set-zoom input:checked').value`)
  assert.equal(await shown(), '100')
  for (const [keys, want] of [[['=', 'Equal', 187], '110'], [['+', 'NumpadAdd', 107], '125'], [['+', 'Equal', 187], '150'], [['+', 'Equal', 187], '150'], [['-', 'Minus', 189], '125'], [['0', 'Digit0', 48], '100'], [['-', 'NumpadSubtract', 109], '90'], [['-', 'Minus', 189], '90'], [['0', 'Numpad0', 96], '100']]) {
    await ctrl(...keys)
    await until(`document.querySelector('#set-zoom input:checked').value === '${want}'`, `${keys[1]} → ${want}%`)
  }
  await press('=', 187)
  await wait(150)
  assert.equal(await shown(), '100', '沒按 Ctrl 就不動')
})

test('三種字體：標題、內文真的換了，字體檔讀得到，不會退回新細明體', async () => {
  await open('#/settings', '#set-font')
  const used = selector => js(`getComputedStyle(document.querySelector(${JSON.stringify(selector)})).fontFamily.split(',')[0].replaceAll('"', '')`)
  for (const [n, title, body] of [[2, 'Frostline Line', 'Frostline Sans'], [3, 'Frostline Round', 'Frostline Round'], [1, 'Frostline Sans', 'Frostline Sans']]) {
    await click(`#set-font label:nth-of-type(${n})`)
    await until(`getComputedStyle(document.querySelector('h1')).fontFamily.replaceAll('"', '').startsWith('${title}')`, `標題換成 ${title}`)
    assert.equal(await used('body'), body)
    for (const font of [title, body]) assert.equal(await js(`document.fonts.load('600 20px "${font}"', '霜線夯頂級').then(l => l.length > 0 && l.every(f => f.status === 'loaded'))`), true, font)
  }
  assert.equal(await js(`[...document.styleSheets].some(s => [...s.cssRules].some(r => /PMingLiU|Noto Serif/.test(r.cssText)))`), false, '沒有會退回新細明體的寫法')
})

test('整輪下來頁面沒有出錯', () => assert.deepEqual(errors, []))
