"""Builds the iDevice Studio logo masters (mark, small-size cut, lockups) as clean path-only SVGs."""
import os, sys, zipfile, io
from fontTools.ttLib import TTFont
from fontTools.pens.svgPathPen import SVGPathPen
from fontTools.pens.transformPen import TransformPen

out, inter_zip = sys.argv[1], sys.argv[2]
os.makedirs(out, exist_ok=True)

BLUE = '#0066CC'


def rr(x, y, w, h, r):
    return (f"M{x+r},{y}H{x+w-r}A{r},{r} 0 0 1 {x+w},{y+r}V{y+h-r}A{r},{r} 0 0 1 {x+w-r},{y+h}"
            f"H{x+r}A{r},{r} 0 0 1 {x},{y+h-r}V{y+r}A{r},{r} 0 0 1 {x+r},{y}Z")


def d_shape(x0, y0, h, r_corner, straight):
    """D: straight left side with rounded corners, right side a half circle of radius h/2."""
    R = h / 2
    xs = x0 + straight
    return (f"M{x0+r_corner},{y0}H{xs}A{R},{R} 0 0 1 {xs},{y0+h}H{x0+r_corner}"
            f"A{r_corner},{r_corner} 0 0 1 {x0},{y0+h-r_corner}V{y0+r_corner}A{r_corner},{r_corner} 0 0 1 {x0+r_corner},{y0}Z")


# --- Mark (256 grid). D 180 wide x 192 high, optically centred (bowl side carries more weight -> shift left 2).
MARK = d_shape(36, 32, 192, 24, 88) + rr(96, 64, 44, 22, 11) + rr(96, 100, 44, 94, 22)
# --- Small-size cut for 16-24 px: on a 16 px grid (1 px = 16 units), bigger counter, 1 px gap, 2 px dot.
SMALL = d_shape(32, 32, 192, 16, 96) + rr(96, 64, 48, 32, 12) + rr(96, 112, 48, 80, 16)


def svg(path_d, fill, w=256, h=256, title='iDevice Studio'):
    return (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {w} {h}" role="img" aria-label="{title}">'
            f'<title>{title}</title><path fill="{fill}" fill-rule="evenodd" d="{path_d}"/></svg>\n')


def write(name, text):
    open(os.path.join(out, name), 'w', encoding='utf-8', newline='\n').write(text)


write('mark.svg', svg(MARK, BLUE))
write('mark-black.svg', svg(MARK, '#000'))
write('mark-small.svg', svg(SMALL, BLUE))
write('mark-small-black.svg', svg(SMALL, '#000'))

# --- Wordmark from Inter Display SemiBold (OFL-1.1), converted to outlines.
z = zipfile.ZipFile(inter_zip)
font = TTFont(io.BytesIO(z.read('extras/ttf/InterDisplay-SemiBold.ttf')))
upm = font['head'].unitsPerEm
cap = font['OS/2'].sCapHeight
gs = font.getGlyphSet()
cmap = font.getBestCmap()
hmtx = font['hmtx']

# Simple pair kerning from the legacy kern table if present (Inter keeps kerning in GPOS; we add manual optics).
MANUAL_KERN = {}  # set after first visual check if needed
TRACK = -0.01  # slight negative tracking for display size, in em


def text_path(text, x, baseline, size):
    s = size / upm
    pen_x = 0.0
    parts = []
    prev = None
    for ch in text:
        g = cmap[ord(ch)]
        if prev:
            pen_x += MANUAL_KERN.get(prev + ch, 0) * upm
        sp = SVGPathPen(gs)
        gs[g].draw(TransformPen(sp, (s, 0, 0, -s, x + pen_x * s, baseline)))
        parts.append(sp.getCommands())
        pen_x += hmtx[g][0] + TRACK * upm
        prev = ch
    return ' '.join(parts), (pen_x - TRACK * upm) * s


def round_cmds(d):
    import re
    return re.sub(r'-?\d+\.\d+', lambda m: f'{float(m.group()):.2f}'.rstrip('0').rstrip('.'), d)


# Horizontal lockup: mark 256 high; wordmark cap height = 40 % of mark height, optically on the D's centre line.
size = 0.40 * 256 * upm / cap
mark_right = 36 + 88 + 96  # 220
gap = 56
baseline = 128 + 0.40 * 256 / 2  # cap block centred on y=128
word, width = text_path('iDevice Studio', mark_right + gap, baseline, size)
total_w = int(mark_right + gap + width + 36)
lock = (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {total_w} 256" role="img" aria-label="iDevice Studio">'
        f'<title>iDevice Studio</title><path fill="{{mark}}" fill-rule="evenodd" d="{MARK}"/>'
        f'<path fill="{{text}}" d="{round_cmds(word)}"/></svg>\n')
write('lockup-horizontal.svg', lock.format(mark=BLUE, text='#1D1D1F'))
write('lockup-horizontal-black.svg', lock.format(mark='#000', text='#000'))
write('lockup-horizontal-white.svg', lock.format(mark='#FFF', text='#FFF'))
write('lockup-horizontal-dark.svg', lock.format(mark='#4DA3FF', text='#F5F5F7'))

# Stacked lockup: mark on top, wordmark centred below.
s_size = 0.22 * 256 * upm / cap
s_word, s_width = text_path('iDevice Studio', 0, 0, s_size)
W = int(max(256, s_width) + 64)
mx = (W - 256) / 2
tx = (W - s_width) / 2
H = 256 + 40 + int(0.22 * 256) + 32
stack = (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {W} {H}" role="img" aria-label="iDevice Studio">'
         f'<title>iDevice Studio</title><g transform="translate({mx:.2f},0)"><path fill="{{mark}}" fill-rule="evenodd" d="{MARK}"/></g>'
         f'<g transform="translate({tx:.2f},{256 + 40 + 0.22 * 256:.2f})"><path fill="{{text}}" d="{round_cmds(s_word)}"/></g></svg>\n')
write('lockup-stacked.svg', stack.format(mark=BLUE, text='#1D1D1F'))
write('lockup-stacked-black.svg', stack.format(mark='#000', text='#000'))
print('written to', out, '| upm', upm, 'cap', cap, '| horizontal width', total_w)
