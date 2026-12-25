"""畫 README 圖片共用的東西：把字變成線條、霜線的配色、海克斯卡片、羽毛標誌。

字一律轉成線條：GitHub 上的圖不能帶字體，用文字的話，沒裝字體的電腦會變成新細明體。
"""
from functools import lru_cache
from pathlib import Path
from fontTools.pens.basePen import BasePen
from fontTools.pens.transformPen import TransformPen
from fontTools.ttLib import TTFont

ROOT = Path(__file__).resolve().parents[2]
ASSETS = ROOT / 'assets'
FACES = {'r': 'sans.ttf', 'b': 'sans-bold.ttf', 'x': 'sans-black.ttf', 'w': 'line.ttf'}   # 一般、粗、最粗、「霜線」兩個字用的

INK, INK2, INK3, HAIR = '#E9EEF3', '#A9B8C6', '#7D8FA0', '#263241'
GROUND, RAISE = '#0E141C', '#151D27'
CYAN, BLUE, VIOLET = '#3FB4D8', '#7A8EE6', '#B264F5'
GAIN, LOSS = '#4DB8DE', '#E2805A'
# 評級的五種金屬，和遊戲裡的標籤同一套（web/css/tokens.css 的 --mS～--mD）
METAL = {'S': ('#FFD6BE', '#F0573F'), 'A': ('#FFF1C6', '#E5A83E'), 'B': ('#FCF7E4', '#CFC190'), 'C': ('#EEF3F7', '#9AA7B3'), 'D': ('#A9AFB5', '#70767D')}
# 標誌：一片極光羽毛（1024 見方），底下是霜線
FEATHER = 'M66 700C130 480 270 350 450 350C640 352 810 340 958 126C930 330 800 512 630 512C510 512 470 470 370 492C250 515 160 590 104 700Z'
VEIN = 'M112 626C190 480 290 414 410 414C520 416 600 470 700 440C790 412 850 330 884 270C850 390 740 458 600 458C500 458 450 476 370 480C250 486 170 540 112 626Z'


@lru_cache(None)
def face(key):
    font = TTFont(ROOT / 'web' / 'fonts' / FACES[key])
    return font, font.getGlyphSet(), font.getBestCmap(), font['head'].unitsPerEm


def wide(text, size, key='b', gap=0):
    font, glyphs, cmap, em = face(key)
    missing = [c for c in text if ord(c) not in cmap]
    if missing: raise SystemExit(f'字體沒有這些字：{missing}')
    return sum(glyphs[cmap[ord(c)]].width for c in text) * size / em + gap * max(0, len(text) - 1)


def num(v):
    s = f'{v:.1f}'
    return s[:-2] if s.endswith('.0') else s


class Slim(BasePen):
    """寫成相對座標、省掉多餘的空格，檔案比一般寫法小一半。已經寫出去的位置記成四捨五入後的，誤差才不會累積"""
    def __init__(self, glyphs):
        super().__init__(glyphs); self.out, self.at, self.from_, self.last = [], (0, 0), (0, 0), ''
    def put(self, op, *points):
        args, base = [], self.at
        for x, y in points:
            x, y = round(x * 10), round(y * 10); args += [x - base[0], y - base[1]]
        self.at = (x, y)
        if op == 'l' and args[1] == 0: op, args = 'h', args[:1]
        elif op == 'l' and args[0] == 0: op, args = 'v', args[1:]
        if op in 'hvl' and not any(args): return
        text = '' if op == self.last and op != 'm' else op
        for v in args:
            t = f'{abs(v) // 10 or ""}{f".{abs(v) % 10}" if v % 10 else ""}' or '0'
            t = '-' + t if v < 0 else t
            if text != op and text[-1:] and t[0] != '-' and not (t[0] == '.' and '.' in text.replace('-', ' ').split(' ')[-1].lstrip(op)): text += ' '
            elif text == '' and t[0] != '-': text = ' '
            text += t
        self.out.append(text); self.last = op
    def _moveTo(self, p): self.put('m', p); self.from_ = self.at
    def _lineTo(self, p): self.put('l', p)
    def _curveToOne(self, a, b, c): self.put('c', a, b, c)
    def _qCurveToOne(self, a, b): self.put('q', a, b)
    def _closePath(self): self.out.append('z'); self.at, self.last = self.from_, 'z'


def word(text, x, y, size, key='b', at='start', gap=0):
    """一段字的線條。y 是底線；at 是 start、middle、end"""
    font, glyphs, cmap, em = face(key)
    x -= {'start': 0, 'middle': .5, 'end': 1}[at] * wide(text, size, key, gap)
    k, pen = size / em, Slim(glyphs)
    for c in text:
        glyph = glyphs[cmap[ord(c)]]
        glyph.draw(TransformPen(pen, (k, 0, 0, -k, x, y)))
        x += glyph.width * k + gap
    return ''.join(pen.out)


def say(text, x, y, size, fill=INK, key='b', at='start', gap=0, extra=''):
    return f'<path fill="{fill}" d="{word(text, x, y, size, key, at, gap)}"{" " + extra if extra else ""}/>'


def shade(id, *stops, way='v', **more):
    """漸層。stops 是 (位置, 顏色[, 透明度])"""
    ends = {'v': 'x1="0" y1="0" x2="0" y2="1"', 'h': 'x1="0" y1="0" x2="1" y2="0"', 'd': 'x1="0" y1="0" x2="1" y2="1"', 'u': 'x1="0" y1="1" x2="1" y2="0"'}[way]
    rest = ''.join(f' {k}="{v}"' for k, v in more.items())
    return f'<linearGradient id="{id}" {ends}{rest}>' + ''.join(f'<stop offset="{s[0]}" stop-color="{s[1]}"' + (f' stop-opacity="{s[2]}"' if len(s) > 2 else '') + '/>' for s in stops) + '</linearGradient>'


def metals():
    return ''.join(shade(f'm{k}', (0, a), (1, b)) for k, (a, b) in METAL.items())


BRAND = shade('brand', (0, CYAN), (.55, BLUE), (1, VIOLET), way='h') + shade('rise', (0, CYAN), (.55, BLUE), (1, VIOLET), way='u') + shade('vein', (0, '#7FE0F5'), (1, '#D3A2FB'), way='h')
CALM = '@media (prefers-reduced-motion:reduce){*{animation:none!important}.moving{display:none}}'


def svg(name, w, h, label, defs, style, body):
    text = f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {w} {h}" width="{w}" height="{h}" role="img" aria-label="{label}"><defs>{defs}</defs><style>{style}{CALM}</style>{body}</svg>\n'
    (ASSETS / name).write_text(text, encoding='utf-8', newline='\n')
    print(f'{name}  {w}×{h}  {len(text.encode()) / 1024:.0f} KB')
