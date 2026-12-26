"""Redraws the two logo lockups with the "PDF Studio" wordmark under the unchanged wax seal."""
import os
from PIL import Image, ImageDraw, ImageFont

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
INK, GOLD = (24, 23, 23, 255), (196, 154, 78, 255)
FONTS = r'C:\Windows\Fonts'

def font(name, size):
    return ImageFont.truetype(os.path.join(FONTS, name), size)

def draw(source, targets, cut, fade=0):
    im = Image.open(os.path.join(ROOT, source)).convert('RGBA')
    W, H = im.size
    y0 = int(H * cut)
    alpha = im.getchannel('A')
    for y in range(y0 - fade, H):  # the soft shadow under the seal fades out instead of ending in a line
        keep = max(0.0, (y0 - y) / fade) if fade else 0.0
        row = alpha.crop((0, y, W, y + 1)).point(lambda a: int(a * keep))
        alpha.paste(row, (0, y))
    im.putalpha(alpha)
    d = ImageDraw.Draw(im)
    u = W / 1536 if W >= 1500 else W / 1100
    big = font('georgiab.ttf', int(150 * u))
    left, right = 'PDF ', 'Studio'
    total = d.textlength(left + right, font=big)
    x, base = (W - total) / 2, y0 + 140 * u
    d.text((x, base), left, font=big, fill=INK, anchor='ls')
    d.text((x + d.textlength(left, font=big), base), right, font=big, fill=GOLD, anchor='ls')
    small = font('segoeui.ttf', int(32 * u))
    line, gap = 'AN ALL-ROUND PDF TOOL', 7 * u
    width = sum(d.textlength(c, font=small) + gap for c in line) - gap
    x, sy = (W - width) / 2, base + 70 * u
    for c in line:
        d.text((x, sy), c, font=small, fill=INK, anchor='ls')
        x += d.textlength(c, font=small) + gap
    ry, mid, span, r = sy + 40 * u, W / 2, 200 * u, 12 * u
    for a, b in ((mid - span, mid - 2 * r), (mid + 2 * r, mid + span)):
        d.line([(a, ry), (b, ry)], fill=GOLD, width=max(2, int(5 * u)))
    d.polygon([(mid, ry - r), (mid + r, ry), (mid, ry + r), (mid - r, ry)], fill=GOLD)
    for t in targets:
        im.save(os.path.join(ROOT, t))

draw('brand/logo-source/logo-lockup-v2.png', ['brand/logo-source/logo-lockup-v3.png', 'docs/logo.png'], 0.553)
draw('src/KcsPdfSigner.App/Assets/logo-lockup.png', ['src/KcsPdfSigner.App/Assets/logo-lockup.png'], 0.575, fade=45)
