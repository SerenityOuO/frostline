import { arrange, h } from '../core/dom.js'
import { RATINGS } from '../core/features.js'
import { api, lag, recall, res, state, set, settled, stale, onChange, ZOOMS } from '../core/data.js'
import { host, send, hear, openOutside } from '../core/host.js'
import { segmented, section, toggle } from '../ui/controls.js'
import { flip, play, still } from '../core/motion.js'
import { tooltip } from '../ui/tooltip.js'
import { big, day, when } from '../core/format.js'
import { updateRows } from '../ui/update.js'
import { toolRow } from '../ui/tool.js'
import { face, myGames, said, time } from '../ui/games.js'
import { undo } from '../ui/undo.js'

// 每一列只寫名稱，怎麼運作滑過名稱才出現。marks 是接在名稱後面的標籤
const row = (name, why, control, key, ...marks) => {
  const title = h('strong', null, name)
  if (why) tooltip(title, () => h('p', null, why))
  return h('div', { class: 'set-row', id: key ? `set-${key}` : null }, h('div', null, title, marks), control)
}
// 中：Riot 不准工具做、或可能算替玩家操作，不保證沒事。自動接受標中、最配隊友不標是使用者決定的
const risk = (level, why) => tooltip(h('span', { class: `risk ${level}`, tabindex: '0' }, level === 'high' ? '高風險' : '中風險'), () => h('p', null, why))

const out = (label, url) => h('a', { class: 'credit', href: url, target: '_blank', rel: 'noopener', onClick: e => openOutside(e, url) }, label)

// 每一站現在是哪一版、有沒有算進平均
const SITE = { aramkit: 'https://aramkit.com/zh-TW', aramhex: 'https://github.com/czgreat/aramhex-data', arammeta: 'https://arammeta.com/?ref=frostline' }
const LEFT = { version: '版本不同，沒算', missing: '目前拿不到', old: '看舊版本時不算', bracket: '不分高低分段，沒算' }
const siteTable = list => h('table', { class: 'plain sites' },
  h('thead', null, h('tr', null, ['網站', '哪裡的玩家', '版本', '更新', '對局', '算進平均'].map(t => h('th', { scope: 'col' }, t)))),
  h('tbody', null, list.map(s => h('tr', null, h('td', null, out(s.name, SITE[s.id])), h('td', null, s.server), h('td', { class: 'num' }, s.version ?? '—'),
    h('td', { class: 'num' }, s.date ? day(s.date) : '—'), h('td', { class: 'num' }, s.matches ? `${big(s.matches)}場` : '—'), h('td', null, s.used ? '有' : LEFT[s.reason])))))

// 平常會自己更新，按了現在就去看一次。有變的那幾格從下面翻上來；換了分段，算不算進去也跟著變
function siteRows(first) {
  let list = first, timer = 0
  const box = h('div', { class: 'sites-box' }, siteTable(list), h('i', { class: 'sites-run', 'aria-hidden': 'true' })), spot = h('div', { class: 'fresh-now', role: 'status' })
  const say = el => { spot.replaceChildren(el); play(spot, [{ opacity: 0 }, { opacity: 1 }], 240) }
  const ready = () => { clearTimeout(timer); say(h('button', { class: 'btn quiet', type: 'button', onClick: renew }, '更新數據')) }
  const show = next => {
    const was = box.firstChild, now = siteTable(next), changed = JSON.stringify(next) !== JSON.stringify(list)
    if (!changed) return false
    list = next
    was.replaceWith(now)
    const old = [...was.querySelectorAll('td')]
    ;[...now.querySelectorAll('td')].filter((td, i) => td.textContent !== old[i]?.textContent).forEach((td, i) => play(td, [{ opacity: 0, transform: 'translateY(12px)' }, { opacity: 1, transform: 'none' }], 560, i * 70))
    return true
  }
  async function renew() {
    say(h('span', null, '更新中'))
    box.style.setProperty('--head', `${box.querySelector('thead').offsetHeight}px`)
    box.classList.toggle('busy', !still())
    const [got] = await Promise.all([api('sources/renew', { method: 'POST', body: '{}' }).catch(() => null), new Promise(r => setTimeout(r, still() ? 0 : 1100))])   // 線至少走完一趟
    box.classList.remove('busy')
    const changed = !!got && show(got.sources)
    if (changed) stale()
    say(h('span', null, got?.paused ? '打完會自己更新' : !got?.asked ? '有網站連不上，晚點再試' : changed ? '更新好了' : '已經是最新的'))
    timer = setTimeout(ready, 6000)
  }
  ready()
  const forget = onChange(patch => { if ('bracket' in patch || 'version' in patch) settled().then(() => api('sources')).then(got => show(got.sources), () => {}) })
  return { rows: [row('三個網站的數據', '平常會自己更新。台服那站規定一個版本只能抓幾次，所以四天看一次；急著要最新的就按這裡。', spot, 'renew'), box], dispose: () => { forget(); clearTimeout(timer) } }
}

// 直播開關和聲音清單。有哪些由主程式決定，和右鍵選單同一份。
// 打開頁面時勾著的和遊戲排在上面，其他開著的程式收起來；之後勾來勾去都不搬家
function broadcast(first) {
  const ask = (what, body) => api(`broadcast/${what}`, { method: 'POST', body: JSON.stringify(body) }).then(draw, refresh)
  const refresh = () => api('broadcast').then(draw, () => {})
  const live = toggle({ label: '直播模式', value: first.running, onChange: on => ask('live', { on }) })
  const group = () => h('div', { class: 'sounds', role: 'group', 'aria-label': '直播帶哪些聲音' })
  const title = row('直播帶哪些聲音', null, null, 'sounds'), list = group(), others = group()
  const more = h('details', { class: 'fold others' }, h('summary', null, '其他開著的程式'), others)
  const kept = new Map()
  function sound(s) {
    const n = { name: h('span'), box: toggle({ label: s.label, value: s.on, onChange: on => ask('sound', { ...n.s, on }) }) }
    n.el = h('label', null, n.name, n.box)
    ;(s.on || s.name === 'League of Legends' ? list : others).append(n.el)
    return n
  }
  function draw({ running, sounds }) {
    live.set(running)
    const now = new Map((sounds ?? []).map(s => [`${s.name}|${s.process}|${s.only}`, s]))
    for (const [key, n] of kept) if (!now.has(key)) { n.el.remove(); kept.delete(key) }
    for (const [key, s] of now) {
      if (!kept.has(key)) kept.set(key, sound(s))
      const n = kept.get(key)
      n.s = s
      n.name.textContent = s.label
      n.box.set(s.on)
    }
    title.hidden = list.hidden = !sounds
    more.hidden = !others.children.length
  }
  draw(first)
  const forget = hear('broadcast', refresh)
  addEventListener('focus', refresh) // 切出去開了別的程式，回來清單要是新的
  return { rows: [row('直播模式（DC 選 720P 也清楚）', null, live, 'live'), title, list, more], draw, dispose: () => { forget(); removeEventListener('focus', refresh) } }
}

// 影片存在哪裡、錄誰的聲音。平常會勾的（遊戲、麥克風、Discord）固定在上面，其他開著的程式收起來
function clipRows(films, first) {
  const problem = h('p', { class: 'problem', role: 'status' }), folder = h('span')
  const tool = toolRow(films.tool, spot => row('ffmpeg', '錄影和剪片都靠它，是免費的影片工具。按了霜線會下載好，放在自己的資料夾裡。', spot, 'ffmpeg'))
  const show = ({ problem: why, folder: at, tool: need }) => {
    tool.show(need)
    problem.textContent = why ?? ''; problem.hidden = !why
    folder.textContent = at.split('\\').slice(-2).join('\\'); folder.title = at
  }
  const line = (label, on, onChange) => h('label', null, h('span', null, label), toggle({ label, value: on, onChange }))
  const usual = h('div', { class: 'sounds', role: 'group', 'aria-label': '影片錄誰的聲音' }), others = h('div', { class: 'sounds' })
  const more = h('details', { class: 'fold others' }, h('summary', null, '其他開著的程式'), others)
  const has = name => state.clipSounds.some(n => n.toLowerCase() === name.toLowerCase())
  const program = s => line(s.label, has(s.name), on => set({ clipSounds: [...state.clipSounds.filter(n => n.toLowerCase() !== s.name.toLowerCase()), ...(on ? [s.name] : [])] }))
  const list = sounds => {
    const [game, ...rest] = sounds.usual
    usual.replaceChildren(program(game), line('麥克風', state.clipMic, on => set({ clipMic: on })), ...rest.map(program))
    others.replaceChildren(...sounds.others.map(program))
    more.hidden = !sounds.others.length
  }
  show(films); list(first)
  const again = () => api('clips').then(show, () => {})
  const reopen = () => { if (!more.contains(document.activeElement)) api('clips/sounds').then(list, () => {}) }   // 切出去開了別的程式，回來清單要是新的
  const forget = [hear('clips', again), onChange(patch => { if ('clipFolders' in patch) again() })]
  addEventListener('focus', reopen)
  return {
    problem, tool, list, dispose: () => { for (const stop of forget) stop(); tool.dispose(); removeEventListener('focus', reopen) },
    rows: [row('影片存在哪裡', '換了地方，之前的影片還是看得到。', h('div', { class: 'set-place' }, folder, h('button', { class: 'btn quiet', type: 'button', onClick: () => send('clipFolder') }, '更改')), 'clipFolder'),
      row('錄誰的聲音', null, null, 'clipSounds'), usual, more],
  }
}

// 自己的戰績：全部清除，或收著的清單裡挑幾場刪。按錯了，下面浮出來的那一條可以還原
function gameRows(first, champions) {
  const FEW = 20
  let all = first, shown = FEW, sure = 0
  const nodes = new Map()
  const clear = h('button', { class: 'btn quiet', type: 'button', onClick: wipe }), list = h('div', { class: 'wipe-list' })
  const more = h('button', { class: 'btn quiet more', type: 'button', onClick: () => { shown += FEW; draw() } })
  const pick = h('details', { class: 'fold others' }, h('summary', null, '只刪某幾場'), list, more)
  const name = g => champions[g.champion]?.name ?? '這一場'
  const line = g => h('div', { class: 'wipe-row', data: { result: g.result ?? '' } }, h('span', { class: 'ico' }, face(champions, g.champion, 30)), h('span', { class: 'wipe-name' }, name(g)), h('b', null, said(g)),
    h('span', { class: 'num' }, `${when(g.at)} ${time(g.at)}`), h('button', { class: 'textlink', type: 'button', 'aria-label': `刪除${name(g)}，${when(g.at)} ${time(g.at)}`, onClick: () => drop([g], `刪掉了${name(g)}`) }, '刪除'))
  const post = async (what, some) => { all = (await api(`games/${what}`, { method: 'POST', body: JSON.stringify({ ids: some.map(g => g.id) }) })).games; draw() }
  async function drop(some, text) {
    try { await post('remove', some) } catch { return }
    undo(text, () => post('restore', some))
  }
  // 全部清除要按兩次
  function calm() { clearTimeout(sure); sure = 0; clear.textContent = '全部清除'; clear.classList.remove('danger') }
  function wipe() {
    if (sure) { calm(); return drop(all, `清掉了 ${all.length} 場`) }
    clear.textContent = `確定清掉全部 ${all.length} 場`
    clear.classList.add('danger')
    sure = setTimeout(calm, 5000)
  }
  function draw() {
    const key = g => `${g.id}|${g.result}`   // 輸贏可能晚一點才知道
    for (const g of all.slice(0, shown)) if (!nodes.has(key(g))) nodes.set(key(g), line(g))
    flip(list, () => arrange(list, all.slice(0, shown).map(g => nodes.get(key(g)))))
    more.hidden = all.length <= shown
    more.textContent = `再顯示 ${Math.min(FEW, all.length - shown)} 場，還有 ${all.length - shown} 場`
    pick.hidden = clear.disabled = !all.length
    calm()
  }
  draw()
  const off = hear('games', () => myGames().then(now => { all = now; draw() }, () => {}))
  return { rows: [row('清除戰績', null, clear, 'games'), pick], dispose: () => { off(); clearTimeout(sure) } }
}

export default async function settings() {
  const [[about, sites, live, films], { now: cast, later: castLater }, { now: sounds, later: soundsLater }] = await Promise.all([
    Promise.all(['about', 'sources', 'live', 'clips'].map(p => api(p).catch(() => null))), recall('broadcast'), recall('clips/sounds')])
  const [mine, champions] = await Promise.all([myGames().catch(() => null), res('champions').catch(() => ({}))]), games = mine && gameRows(mine, champions)
  const controls = {} // 設定名稱 → 畫面上的開關
  const behind = lag(live?.gameVersion)   // 遊戲改版了、統計還沒跟上（或反過來），平常是空的
  const flag = (key, name, why, ...marks) => row(name, why, controls[key] = toggle({ label: name, value: !!state[key], onChange: v => set({ [key]: v }) }), key, ...marks)
  const pick = (key, name, why, options) => row(name, why, controls[key] = segmented({ label: name, value: state[key] ?? options[0].value, options, onChange: v => set({ [key]: v }) }), key)
  const stream = cast && broadcast(cast), clips = films && sounds && clipRows(films, sounds), updates = await updateRows(row), kept = sites && siteRows(sites.sources)
  const el = h('div', { class: 'page settings' },
    h('h1', null, '設定'),
    h('div', { class: 'half' },   // 全螢幕時分成左右兩邊（wide.css），平常一路往下排
      section('game', '遊戲中', null,
        flag('autoAccept', '自動接受對戰', '找到對局約 1 秒後，代替你按客戶端的「接受」，人不在也會按。想拒絕可以自己先按。',
          risk('mid', '它會替你按客戶端的按鈕。Riot 的服務條款寫明，用自動化程式可能停權；沒有點名自動接受，也沒有說可以。')),
        flag('overlaySelect', '選角顯示英雄評級', '選角時直接畫在英雄聯盟客戶端的選角畫面上，每張英雄卡片、候補席和你手上的英雄都標出 T0～T4 和勝率。只顯示，不會幫你選。'),
        flag('fitMine', '標出最配隊友的英雄', '選完卡之後，照隊友缺什麼和英雄勝率，標出你該拿候補席的哪一位；手上這位最配就標在手上。照 AramMeta 的台服陣容資料推估，不分高低分段，也不知道你會不會玩，所以不寫數字。'),
        flag('fitMates', '隊友換誰比較好', '選完卡之後，滑鼠移到隊友那一列才出現：換成誰、那位的 T 級和勝率。不用換的寫「最配隊友」。客戶端不會說他有沒有那位英雄，只能當參考。'),
        flag('writeBuilds', '把出裝放進商店', '選好英雄後，在遊戲商店多一個「霜線」分頁。只會動自己建立的那一份，你原本的配置不會改。'),
        flag('overlayAugments', '選海克斯時顯示評價', '三個選項出現時，標出哪個比較適合這位英雄。', risk('mid', 'Riot 不准工具顯示海克斯的勝率。服務條款也寫了，用未授權的第三方程式可能被處分。')),
        pick('augmentStyle', '評價怎麼顯示', '數字是跟這位英雄平常勝率的差距。', [{ value: 'tier', label: '只看等級' }, { value: 'number', label: '等級和數字' }]),
        pick('tierNames', '評級叫法', '浮窗和這裡的排行榜都會一起換，英雄固定寫 T0～T4。', [{ value: 'words', label: '夯～拉完了' }, { value: 'letters', label: 'S～D' }]),
        flag('foeDamage', '跟著對面換防禦裝', '對面大多打物理、或大多打魔法時，推薦的防禦裝會換成擋得住的。照每位英雄平常打的傷害估的，不是統計出來的，所以寫的勝率不會變。',
          risk('mid', 'Riot 不喜歡工具在對局中替玩家下結論。服務條款也寫了，用未授權的第三方程式可能被處分。')),
        RATINGS && flag('overlayRatings', '開局顯示每個人的隱藏分', '載入畫面時出現，進場後自動收起。按 Alt+` 可以再叫出來。', h('kbd', null, 'Alt+`'), risk('mid', 'Riot 不准工具推算隱藏分，但沒有寫會罰玩家。'))),
      clips && section('clips', '自動剪片', null,
        flag('clips', '打完自動剪出精彩片段', '打的時候在背景錄遊戲畫面，打完把擊殺剪成一段一段，放在左邊的「影片」。只支援 NVIDIA 顯示卡。改了下一場開始算。'), clips.problem, clips.tool,
        pick('clipStreak', '幾連殺以上才剪', '「都要」是雙殺以上，加上特別精彩的單殺，例如殘血反殺。一瞬間把兩個人以上打到重傷的，選哪個都會剪。', [{ value: 1, label: '都要' }, { value: 2, label: '雙殺' }, { value: 3, label: '三殺' }, { value: 4, label: '四殺' }, { value: 5, label: '五殺' }]), clips.rows,
        pick('clipHeight', '解析度', '橫式影片的大小，不會比遊戲本身大。直式固定 1080×1920。', [{ value: 1080, label: '1080p' }, { value: 1440, label: '2K' }, { value: 2160, label: '4K' }]),
        pick('clipLimit', '最多留多少', '超過就從最舊的開始刪，收藏的不刪。', [{ value: 10, label: '10 GB' }, { value: 20, label: '20 GB' }, { value: 50, label: '50 GB' }, { value: 0, label: '不限' }]))),
    h('div', { class: 'half' },
      section('tools', '複製 ID 與直播', null,
        flag('convertId', '自動轉換 ID'),
        flag('idTwoLines', '名稱和 # 分成兩行'),
        stream?.rows),
      RATINGS && section('rating', '隱藏分', null,
        flag('idleFill', '閒時補資料', '沒在打的時候，慢慢查以前同場玩家的紀錄，分數會更準。打遊戲時一定不會跑。', risk('mid', '會用你的登入去查很多玩家的戰績，這不是 Riot 公開的介面。')),
        row('清掉存下來的對戰紀錄', '分數會重新從零開始算。統計資料不受影響。', h('button', { type: 'button', class: 'btn quiet danger', onClick: e => wipe(e.currentTarget) }, '清掉'), 'wipe')),
      section('look', '畫面', null,
        pick('theme', '顏色', null, [{ value: 'system', label: '跟著系統' }, { value: 'dark', label: '深色' }, { value: 'light', label: '淺色' }]),
        pick('font', '字體', null, [{ value: 'sans', label: '俐落', class: 'face-sans' }, { value: 'line', label: '剛硬', class: 'face-line' }, { value: 'round', label: '圓潤', class: 'face-round' }]),
        pick('zoom', '大小', '也可以按 Ctrl 加 + 或 −。', ZOOMS.map(value => ({ value, label: `${value}%` }))),
        pick('motion', '動畫', '系統關掉動畫時，這裡也會跟著關。', [{ value: 'on', label: '開' }, { value: 'off', label: '關' }])),
      section('app', '程式', null,
        flag('startWithWindows', '開機自動啟動', '會待在右下角，不會跳出視窗。'),
        flag('sleepInGame', '遊戲時收起視窗', '和遊戲在同一個螢幕才會收，打完自己回來。放在另一個螢幕的會留著。'),
        row('回報問題', '按了會打開資料夾，已經選好的那個檔案就是紀錄檔，把它拖到聊天視窗傳出來就好。裡面沒有密碼，也沒有玩家名字。', h('button', { class: 'btn quiet', type: 'button', onClick: () => send('report') }, '打開紀錄檔'), 'report')),
      games && section('games', '戰績', null, games.rows),
      updates && section('update', '更新', null, updates.rows),
      section('data', '資料', null,
        row('看哪個版本的統計', null, segmented({ label: '版本', value: state.info.version, options: state.versions.map((v, i) => ({ value: v.version, label: v.version })), onChange: v => set({ version: v === state.versions[0].version ? 'latest' : v }) }), 'version', behind && h('span', { class: 'risk mid behind' }, behind)),
        pick('bracket', '看哪些分段的統計', '高分段只有國服兩站分得出來。', [{ value: 'all', label: '全分段' }, { value: 'high', label: '高分段' }]),
        kept?.rows[0], h('div', { id: 'set-sources' }, kept?.rows[1],
        h('details', { class: 'fold' }, h('summary', null, h('strong', null, '來源與聲明')), h('div', { class: 'sources' },
          h('p', null, `勝率和海克斯是這幾站的平均：國服兩站按場數合成一份，再和台服平均。出裝、技能、選取率和藍紅方只有 ARAMKit 有。${live?.gameVersion ? `你的英雄聯盟是 ${live.gameVersion} 版。` : ''}`),
          h('p', null, out('海克斯大亂鬥統計資料（github.com/czgreat/aramhex-data）', SITE.aramhex), '，CC BY-NC 4.0。　', out('Data: AramMeta', SITE.arammeta), '，只收台港澳伺服器。'),
          RATINGS && h('p', null, '隱藏分是這台電腦自己推估的，不是 Riot 的真實數字，也不會上傳到任何地方。'),
          h('p', null, `霜線不是 Riot Games 的產品，也沒有得到 Riot 認可。Riot 的規定不允許第三方工具顯示海克斯勝率${RATINGS ? '或推算隱藏分' : ''}，請自己衡量帳號風險。`),
          h('p', null, '想看別人怎麼說：', out('OP.GG', 'https://op.gg/zh-tw/lol/modes/aram-mayhem'), '　', out('Blitz', 'https://blitz.gg/lol/aram-mayhem'), '　', out('ARAMKit 部落格', 'https://aramkit.com/zh-TW/blog')),
          about ? h('p', { class: 'num' }, `霜線 ${about.version}　統計快取 ${about.cacheMB} MB　記憶體 ${about.memoryMB} MB`) : null))))))
  castLater?.then(got => stream?.draw(got), () => {})
  soundsLater?.then(got => clips?.list(got), () => {})
  // 從搜尋點某個開關進來：直接捲到那一項，亮一下
  const entered = () => {
    const at = history.state?.focus && el.querySelector(`#set-${history.state.focus}`)
    if (!at) return
    history.replaceState({ ...history.state, focus: null }, '')   // 用過就清掉，不然在這頁改設定重畫時又會跳回來
    at.scrollIntoView({ block: 'center' })
    play(at, [{ background: 'var(--raise)' }, { background: 'var(--raise)', offset: .6 }, { background: 'transparent' }], 1600)
  }
  const forget = onChange(patch => { for (const key in patch) controls[key]?.set(patch[key]) })
  return { el, entered, dispose: () => { forget(); stream?.dispose(); clips?.dispose(); updates?.dispose(); kept?.dispose(); games?.dispose() } }
}
// 清除不能復原：第一下只是改成確認，再按一次才真的清
function wipe(button) {
  if (button.dataset.sure) { send('wipeRatings'); if (!host) api('rating/wipe', { method: 'POST' }).catch(() => {}); button.textContent = '已清掉'; button.disabled = true; return }
  button.dataset.sure = '1'
  button.textContent = '確定清掉，不能復原'
  setTimeout(() => { if (!button.disabled) { delete button.dataset.sure; button.textContent = '清掉' } }, 5000)
}
