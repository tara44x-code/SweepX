"""Generates SweepX neon broom icon (multi-size .ico + preview png)."""
import sys
from PIL import Image, ImageDraw, ImageFilter

S = 1024
out_dir = sys.argv[1]

def layer():
    return Image.new("RGBA", (S, S), (0, 0, 0, 0))

def broom(draw, w_scale=1.0, col_handle=(0, 240, 255, 255), col_brist=(255, 43, 214, 255)):
    # handle: from top-right to centre
    draw.line([(790, 170), (520, 520)], fill=col_handle, width=int(46 * w_scale))
    draw.ellipse([790 - 34, 170 - 34, 790 + 34, 170 + 34], fill=col_handle)
    # binding band
    draw.polygon([(470, 470), (580, 560), (545, 600), (430, 510)], fill=col_handle)
    # bristle fan (towards bottom-left)
    fan = [(430, 520), (545, 610), (430, 860), (330, 890), (180, 720), (190, 640)]
    draw.polygon(fan, outline=col_brist, width=int(26 * w_scale))
    # bristle lines
    for a, b in [((470, 575), (300, 820)), ((505, 600), (390, 860)), ((440, 545), (230, 735))]:
        draw.line([a, b], fill=col_brist, width=int(18 * w_scale))

base = Image.new("RGBA", (S, S), (0, 0, 0, 0))
bg = ImageDraw.Draw(base)
bg.rounded_rectangle([40, 40, S - 40, S - 40], radius=220, fill=(13, 11, 30, 255),
                     outline=(60, 40, 120, 255), width=10)

glow = layer()
broom(ImageDraw.Draw(glow), 2.2)
glow = glow.filter(ImageFilter.GaussianBlur(38))
base = Image.alpha_composite(base, glow)
glow2 = layer()
broom(ImageDraw.Draw(glow2), 1.4)
glow2 = glow2.filter(ImageFilter.GaussianBlur(14))
base = Image.alpha_composite(base, glow2)
core = layer()
broom(ImageDraw.Draw(core), 1.0)
base = Image.alpha_composite(base, core)
hot = layer()
broom(ImageDraw.Draw(hot), 0.35, (220, 255, 255, 255), (255, 210, 245, 255))
base = Image.alpha_composite(base, hot)

# sparkles
sp = ImageDraw.Draw(base)
for x, y, r in [(200, 300, 16), (300, 200, 10), (720, 760, 14), (840, 600, 9)]:
    sp.ellipse([x - r, y - r, x + r, y + r], fill=(200, 255, 255, 230))

base.save(f"{out_dir}/icon.png")
base.resize((256, 256), Image.LANCZOS).save(f"{out_dir}/logo256.png")
base.save(f"{out_dir}/SweepX.ico", sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
