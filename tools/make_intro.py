"""Converts the SweepX intro GIF into brightened JPEG frames for the app (WPF can't play GIFs)."""
import sys, os
from PIL import Image, ImageSequence, ImageEnhance
src, out = sys.argv[1], sys.argv[2]
os.makedirs(out, exist_ok=True)
im = Image.open(src)
for i, fr in enumerate(ImageSequence.Iterator(im)):
    f = fr.convert("RGB")
    f = ImageEnhance.Brightness(f).enhance(2.4)
    f = ImageEnhance.Contrast(f).enhance(1.15)
    f.save(os.path.join(out, f"f{i:02d}.jpg"), quality=88)
print(i + 1, "frames")
