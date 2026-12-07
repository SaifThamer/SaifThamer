"""Draw the Basma Pro fingerprint icon and save it as basma.ico (needs Pillow)."""
from pathlib import Path

from PIL import Image, ImageDraw

S = 1024
img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
d = ImageDraw.Draw(img)
d.rounded_rectangle((40, 40, S - 40, S - 40), radius=220, fill=(11, 79, 138, 255))
c, w = S // 2, 40
for i, r in enumerate((90, 165, 240, 315)):
    ry = r * 1.18
    d.arc((c - r, c + 40 - ry, c + r, c + 40 + ry), start=165 - i * 4, end=375 + i * 4 - (40 if i == 2 else 0),
          fill="white", width=w)
d.line((c, c - 20, c, c + 230), fill="white", width=w)
d.line((c - 90, c + 40, c - 90, c + 280), fill="white", width=w)
d.line((c + 90, c + 40, c + 90, c + 170), fill="white", width=w)
out = Path(__file__).with_name("basma.ico")
img.save(out, sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
img.resize((256, 256), Image.LANCZOS).save(Path(__file__).with_name("basma.png"))
print("wrote", out)
