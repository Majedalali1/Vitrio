"""The two pictures of the setup, made from the program's icon:  python tools/setup-art.py folder"""
import os, sys
from PIL import Image, ImageDraw, ImageFilter

out = sys.argv[1]
os.makedirs(out, exist_ok=True)
icon = Image.open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Assets", "icon-256.png")).convert("RGBA")
icon.resize((174, 174), Image.LANCZOS).save(os.path.join(out, "small.png"))
w, h = 480, 918  # the tall one of the last page, for a screen at 300 %
pic = Image.new("RGBA", (w, h))
d = ImageDraw.Draw(pic)
top, low = (38, 54, 56), (9, 13, 14)
for y in range(h):
    t = y / (h - 1)
    d.line([(0, y), (w, y)], fill=tuple(round(a + (b - a) * t) for a, b in zip(top, low)) + (255,))
glow = Image.new("RGBA", (w, h))
ImageDraw.Draw(glow).ellipse([60, 270, 420, 630], fill=(125, 235, 205, 70))
pic.alpha_composite(glow.filter(ImageFilter.GaussianBlur(70)))
big = icon.resize((250, 250), Image.LANCZOS)
pic.alpha_composite(big, ((w - 250) // 2, 325))
pic.convert("RGB").save(os.path.join(out, "side.png"))
