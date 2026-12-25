"""產生 README 的三步圖和功能總覽（assets/steps*.svg、grid*.svg）。

用法：python tools/readme/build.py [steps|grid ...]   不寫就全部重做
要裝 fontTools。改字、改顏色都在這裡改，不要直接改 svg：字已經變成線條，看不懂也改不動。
每張都有電腦版和手機版（檔名多 -phone）：手機上圖只有三百多像素寬，電腦版的字會小到看不見。

首圖和下載按鈕（hero.svg、download.svg）是手寫的，使用者指定要維持原本的樣子，不在這裡產生。
原則是乾淨：一張圖只講一件事，不放裝飾，也不動。
"""
import sys
from draw import *

DEEP = shade('deep', (0, '#1F8FB8'), (.5, '#5A6FE0'), (1, '#9A45EA'), way='h')   # 和下載按鈕同一組顏色


def rim(w, h, r=26): return f'<rect x="1" y="1" width="{w - 2}" height="{h - 2}" rx="{r - 1}" fill="none" stroke="#fff" stroke-opacity=".1" stroke-width="2"/>'
def board(w, h, body, r=26): return f'<rect width="{w}" height="{h}" rx="{r}" fill="{GROUND}"/>{body}{rim(w, h, r)}'


def icon(x, y, size):
    k = size / 256
    return f'<g transform="translate({num(x)} {num(y)}) scale({k:.4f})"><rect width="256" height="256" rx="46" fill="#0D141C" stroke="#fff" stroke-opacity=".18" stroke-width="5"/><g transform="translate(0 2) scale(.25)"><path fill="url(#rise)" d="{FEATHER}"/><path fill="url(#vein)" opacity=".55" d="{VEIN}"/></g><rect x="0" y="175" width="256" height="6" fill="#EAF3F8"/></g>'


# 每一步只畫一個主角：按鈕、下載回來的檔案、遊戲裡看到的評級
def tapped(cx, cy, k):
    """和首頁的下載按鈕（assets/download.svg）長得一樣，新手才對得起來"""
    text, s, w, h = '立即下載霜線', 23 * k, 246 * k, 62 * k; full = s * 1.5 + wide(text, s, 'b', 1); x = cx - full / 2; ax = x + s * .45
    return (f'<rect x="{num(cx - w / 2)}" y="{num(cy - h / 2)}" width="{num(w)}" height="{num(h)}" rx="{num(h / 2)}" fill="url(#deep)"/>'
            f'<path fill="none" stroke="#fff" stroke-width="{num(s * .16)}" stroke-linecap="round" stroke-linejoin="round" d="M{num(ax)} {num(cy - s * .55)}V{num(cy + s * .17)}M{num(ax - s * .32)} {num(cy - s * .13)}L{num(ax)} {num(cy + s * .19)}L{num(ax + s * .32)} {num(cy - s * .13)}M{num(ax - s * .44)} {num(cy + s * .52)}H{num(ax + s * .44)}"/>'
            + say(text, x + s * 1.5, cy + s * .37, s, '#fff', 'b', gap=1))


def opened(cx, cy, k): return icon(cx - 49 * k, cy - 49 * k, 98 * k)
def rated(cx, cy, k): return say('夯', cx, cy + 35 * k, 98 * k, 'url(#mS)', 'x', 'middle')


STEPS = [('按下載', '上面那顆大按鈕', tapped), ('打開它', '點剛下載的檔案，自己會裝好', opened), ('開遊戲', '進大混戰就自己標好', rated)]


def steps():
    defs = BRAND + DEEP + metals()
    label = '三步就好：第一步按上面的下載按鈕，第二步打開下載好的檔案、自己會裝好，第三步開遊戲，進大混戰就自己標好'
    knot = lambda x, y, r, n: f'<circle cx="{num(x)}" cy="{num(y)}" r="{r}" fill="{GROUND}" stroke="#EAF6FC" stroke-width="2.4"/>{say(str(n), x, y + r * .4, r * 1.1, INK, "x", "middle")}'
    w, h, line, body = 1280, 344, 188, f'<path stroke="#EAF6FC" stroke-width="2.4" d="M0 188H1280"/>'
    for i, (title, text, art) in enumerate(STEPS):
        x = w * (i + .5) / 3
        body += art(x, 92, 1) + knot(x, line, 21, i + 1) + say(title, x, 262, 35, at='middle') + say(text, x, 303, 21.5, INK2, 'r', 'middle')
    svg('steps.svg', w, h, label, defs, '', board(w, h, body))
    w, h, line, body = 720, 552, 66, '<path stroke="#EAF6FC" stroke-width="2.6" d="M66 0V552"/>'
    for i, (title, text, art) in enumerate(STEPS):
        y = h * (i + .5) / 3
        body += art(582, y, .92) + knot(line, y, 27, i + 1) + say(title, 124, y - 6, 43) + say(text, 125, y + 40, 28 if len(text) < 13 else 25, INK2, 'r')
    svg('steps-phone.svg', w, h, label, defs, '', board(w, h, body))


# 功能總覽。圖示是 24 見方的線條
GRID = [
    ('選角評級', '三張卡誰最強', 'M3.5 7H8V17H3.5ZM10 4.5H14V19.5H10ZM16 7H20.5V17H16Z'),
    ('最配隊友', '隊伍缺什麼就換誰', 'M4 8.5H18.5L15 5M20 15.5H5.5L9 19'),
    ('海克斯推薦', '拿哪張直接標出來', 'M12 2.8L20 7.4V16.6L12 21.2L4 16.6V7.4ZM12 8.2L13.2 10.8L15.8 12L13.2 13.2L12 15.8L10.8 13.2L8.2 12L10.8 10.8Z'),
    ('自動出裝', '商店裡已經擺好', 'M20.5 3.5L19.5 8L10.5 17L7 13.5L16 4.5ZM5 12L12 19M7.6 16.4L3.8 20.2'),
    ('防裝跟著換', '看對面打什麼傷害', 'M12 3L19.5 5.7V11.3C19.5 15.9 16.5 19.3 12 21.2C7.5 19.3 4.5 15.9 4.5 11.3V5.7ZM8.6 11.8L11.2 14.4L15.6 9.6'),
    ('自動剪片', '連殺剪成短片', 'M3.5 5.5H20.5V18.5H3.5ZM10.2 9L15 12L10.2 15ZM7 5.5V18.5M17.6 5.5V18.5'),
    ('自己的戰績', '打完自動記好', 'M3 12H21M6 12V7M11 12V17M16 12V6M6 7V6.9M11 17V17.1M16 6V5.9'),
    ('資料庫', '英雄、裝備隨時查', 'M10.5 4A6.5 6.5 0 1 0 10.5 17A6.5 6.5 0 0 0 10.5 4ZM15.3 15.3L20.5 20.5'),
    ('自動接受', '找到對局自己按', 'M12 3A9 9 0 1 0 12 21A9 9 0 0 0 12 3ZM8 12.3L10.8 15.1L16.2 9.4'),
    ('直播模式', '朋友看分享也清楚', 'M12 12V12.01M8.8 15.2A4.5 4.5 0 0 1 8.8 8.8M15.2 8.8A4.5 4.5 0 0 1 15.2 15.2M5.8 18.2A8.8 8.8 0 0 1 5.8 5.8M18.2 5.8A8.8 8.8 0 0 1 18.2 18.2'),
    ('轉換 ID', '怪字元自動清掉', 'M9.5 4L7.5 20M16.5 4L14.5 20M4.5 9H20.5M3.5 15H19.5'),
    ('自動更新', '有新版自己換好', 'M19.6 10A8 8 0 0 0 5.4 7.4L3.5 9.5M3.5 4.6V9.5H8.4M4.4 14A8 8 0 0 0 18.6 16.6L20.5 14.5M20.5 19.4V14.5H15.6')]


def grid():
    """一整塊底板，用細線分格。電腦四欄、手機兩欄"""
    for name, cols, tw, th, a, b, at in (('grid.svg', 4, 320, 112, 25, 18.5, (30, 41, 80, 51, 82)), ('grid-phone.svg', 2, 360, 178, 32, 25, (32, 28, 32, 106, 146))):
        rows = len(GRID) // cols; w, h = cols * tw, rows * th; k = a / 25 * 1.25; body = ''
        for i, (title, text, art) in enumerate(GRID):
            x, y = i % cols * tw, i // cols * th; ix, iy, tx, t1, t2 = at
            body += f'<g transform="translate({x + ix} {y + iy}) scale({k:.3f})" fill="none" stroke="#8FD0EA" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><path d="{art}"/></g>{say(title, x + tx, y + t1, a)}{say(text, x + tx, y + t2, b, INK2, "r")}'
        lines = ''.join(f'M{c * tw} 0V{h}' for c in range(1, cols)) + ''.join(f'M0 {r * th}H{w}' for r in range(1, rows))
        svg(name, w, h, '全部功能：' + '、'.join(g[0] for g in GRID), '', '', board(w, h, f'<path stroke="#fff" stroke-opacity=".08" stroke-width="2" d="{lines}"/>{body}'))


JOBS = {'steps': steps, 'grid': grid}
if __name__ == '__main__':
    for job in sys.argv[1:] or JOBS: JOBS[job]()
