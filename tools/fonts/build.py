"""把三套開源字體（SIL OFL 1.1）裁成霜線要用的字和粗細，放進 web/fonts。網頁和遊戲裡的標籤讀同一份檔，所以兩邊、每台電腦看起來都一樣。

用法：python tools/fonts/build.py <放原始字體的資料夾>
原始字體都來自 https://github.com/google/fonts 的 ofl/：
  NotoSansTC[wght].ttf（Windows 內建的 NotoSansTC-VF.ttf 也可以）、WDXLLubrifontTC-Regular.ttf、ChironGoRoundTC[wght].ttf
要裝 fontTools。改過的字體照授權換了名字，授權全文在 web/fonts/OFL.txt。
"""
import sys
from copy import deepcopy
from pathlib import Path
from fontTools import subset
from fontTools.ttLib import TTFont
from fontTools.varLib import instancer

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / 'web' / 'fonts'
# 粗細只做三種，剛好夠用：內文、粗、最粗。中間的 580 給 500～700 用，肉眼分不出來，檔案少一半
WEIGHTS = {'': (400, 400), '-bold': (580, 600), '-black': (900, 900)}
FACES = {'sans': ('Frostline Sans', 'NotoSansTC*.ttf'), 'line': ('Frostline Line', 'WDXLLubrifontTC*.ttf'), 'round': ('Frostline Round', 'ChironGoRoundTC*.ttf')}
ASCENT, DESCENT, WIN = 1.0, -0.2, (1.16, .288)   # 三套都用同一組上下高度，換字體時文字不會跳位


def letters():
    """要留哪些字：常用字 5401 個、標點，加上程式和遊戲名稱裡出現過的字。其他的（少見的玩家名字）交給電腦上原本的字體。"""
    keep = set(range(0x20, 0x7F)) | set(range(0xA0, 0x180)) | set(map(ord, '—–‘’“”…‰′″※←↑→↓↖↗↘↙⇒−×÷±≠≤≥∞≈□■△▲▽▼◇◆○●◎★☆♪♫\u200b\ufeff'))
    for lead in range(0xA1, 0xC7):
        for trail in [*range(0x40, 0x7F), *range(0xA1, 0xFF)]:
            if lead == 0xC6 and trail > 0x7E: continue
            keep |= {ord(c) for c in bytes([lead, trail]).decode('big5', 'ignore')}
    for file in [*(ROOT / 'web').rglob('*.js'), *(ROOT / 'app').rglob('*.cs'), ROOT / 'docs' / '使用說明.md', Path(__file__).with_name('遊戲裡的字.txt')]:
        if not {'obj', 'bin'} & set(file.parts): keep |= {ord(c) for c in file.read_text(encoding='utf-8') if ord(c) > 0x2E00}
    return keep


def rename(font, family, weight, notice):
    style = {400: 'Regular', 600: 'SemiBold', 900: 'Black'}[weight]
    table = font['name']
    license_, url = 'This Font Software is licensed under the SIL Open Font License, Version 1.1.', 'https://openfontlicense.org'
    table.names = []
    full = family if weight == 400 else f'{family} {style}'
    for key, text in {0: notice, 1: full, 2: 'Regular', 3: f'{full}; for frostline', 4: full, 5: 'Version 1.000', 6: full.replace(' ', ''), 13: license_, 14: url, 16: family, 17: style}.items():
        table.setName(text, key, 3, 1, 0x409)
    font['OS/2'].usWeightClass = weight
    font['OS/2'].fsSelection = font['OS/2'].fsSelection & ~0b100001 | 0b1000000
    font['head'].macStyle = 0


def level(font):
    em, os2, hhea = font['head'].unitsPerEm, font['OS/2'], font['hhea']
    hhea.ascent, hhea.descent, hhea.lineGap = round(ASCENT * em), round(DESCENT * em), 0
    os2.sTypoAscender, os2.sTypoDescender, os2.sTypoLineGap = round(.88 * em), round(-.12 * em), 0
    os2.usWinAscent, os2.usWinDescent = round(WIN[0] * em), round(WIN[1] * em)


def fatten(font, by, bigger):
    """滑油字只有一種粗細，T0、NPC 這種評級要更有份量：英文和數字每一筆往外長 by（每 1000 單位），中文筆畫多、加粗會糊掉，維持原樣；整個字再放大 bigger 倍。往外長的算法和 FreeType 的 Embolden 一樣。"""
    glyf, em = font['glyf'], font['head'].unitsPerEm
    half, down = by / 1000 * em / 2, (bigger - 1) * .38 * em / bigger   # 放大是以底線為準，中文字的中心會跟著跑上去，要拉回來
    chinese = {name for code, name in font.getBestCmap().items() if code > 0x2E00}
    for name in glyf.keys():
        glyph = glyf[name]
        if glyph.isComposite() or glyph.numberOfContours <= 0: continue
        points, first, moved = [tuple(p) for p in glyph.coordinates], 0, [(0.0, 0.0)] * len(glyph.coordinates)
        # 外圈有的字體順時針、有的逆時針，看面積正負就知道往哪一邊才是往外
        starts = [0, *(e + 1 for e in glyph.endPtsOfContours[:-1])]
        area = sum(points[i - 1 if i > a else e][0] * points[i][1] - points[i][0] * points[i - 1 if i > a else e][1] for a, e in zip(starts, glyph.endPtsOfContours) for i in range(a, e + 1))
        side = 1 if area < 0 else -1
        for last in glyph.endPtsOfContours:
            ring = [i for i in range(first, last + 1) if points[i] != points[i - 1 if i > first else last]]
            for at, i in enumerate(ring):
                (ax, ay), (bx, by_), (cx, cy) = points[ring[at - 1]], points[i], points[ring[(at + 1) % len(ring)]]
                (ix, iy), (ox, oy) = (bx - ax, by_ - ay), (cx - bx, cy - by_)
                li, lo = (ix * ix + iy * iy) ** .5, (ox * ox + oy * oy) ** .5
                if not li or not lo: continue
                ix, iy, ox, oy = ix / li, iy / li, ox / lo, oy / lo
                d = ix * ox + iy * oy
                if d <= -.9375: continue
                q, short = side * (oy * ix - ox * iy), min(li, lo)
                scale = half / (d + 1) if half * q <= short * (d + 1) else short / q
                moved[i] = (-(iy + oy) * scale * side, (ix + ox) * scale * side)
            first = last + 1
        for i, (dx, dy) in enumerate(moved): glyph.coordinates[i] = (points[i][0], points[i][1] - down) if name in chinese else (points[i][0] + dx, points[i][1] + dy)
        glyph.coordinates.toInt()
        glyph.recalcBounds(glyf)
    font['head'].unitsPerEm = round(em / bigger)


def slim(font):
    """「坦克·戰士」中間的點，有的字體佔一整個字，有的只佔四分之一。一律改成點的左右各留 .08 個字，不然換了字體，卡片上會寫不下兩個流派。"""
    glyf, em, name = font['glyf'], font['head'].unitsPerEm, 'frostline.dot'
    dot = deepcopy(glyf[font.getBestCmap()[0xB7]])   # 有的字體裡「•」用的是同一個圖形，所以另外做一個
    side = round(.08 * em)
    dot.coordinates.translate((side - dot.xMin, 0))
    dot.recalcBounds(glyf)
    font.setGlyphOrder([*font.getGlyphOrder(), name])
    glyf[name], font['hmtx'][name] = dot, (dot.xMax + side, side)
    for table in font['cmap'].tables:
        if table.isUnicode() and 0xB7 in table.cmap: table.cmap[0xB7] = name


def cut(font, keep):
    options = subset.Options(layout_features=['kern', 'tnum', 'palt', 'ccmp', 'locl', 'mark', 'mkmk'], notdef_outline=True, hinting=False, drop_tables=['DSIG', 'BASE', 'VORG', 'vhea', 'vmtx', 'STAT', 'MATH'], name_IDs=['*'])
    worker = subset.Subsetter(options)
    worker.populate(unicodes=keep)
    worker.subset(font)


def main(source):
    keep = letters()
    OUT.mkdir(parents=True, exist_ok=True)
    for key, (family, pattern) in FACES.items():
        path = next(Path(source).glob(pattern))
        font = TTFont(path)
        notice = font['name'].getDebugName(0) or ''
        have = keep & set(font.getBestCmap())
        cut(font, keep)
        if key == 'line': fatten(font, 34, 1.1)
        variable = 'fvar' in font
        for tail, (at, weight) in (WEIGHTS if variable else {'': (None, 900)}).items():
            one = instancer.instantiateVariableFont(font, {'wght': at}, inplace=False) if variable else font
            slim(one)
            rename(one, family, weight, notice)
            level(one)
            to = OUT / f'{key}{tail}.ttf'
            one.save(to)
            print(f'{to.name}：{len(have)} 個字，{to.stat().st_size / 1e6:.1f} MB')
        missing = sorted(c for c in keep - have if c > 0x2E00)
        print(f'  {family} 沒有的字 {len(missing)} 個：{"".join(map(chr, missing[:60]))}')


if __name__ == '__main__':
    main(sys.argv[1])
