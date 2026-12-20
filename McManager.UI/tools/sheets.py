# Contact sheets: 2x2 screenshots per image, labelled, for quick review.
# Usage: python3 tools/sheets.py shots/light sheets/light
import sys, os
from PIL import Image, ImageDraw, ImageFont

src, out = sys.argv[1], sys.argv[2]
os.makedirs(out, exist_ok=True)
files = sorted(f for f in os.listdir(src) if f.endswith('.png'))
W, H = 960, 600
try:
    font = ImageFont.truetype('/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf', 18)
except Exception:
    font = ImageFont.load_default()
for i in range(0, len(files), 4):
    sheet = Image.new('RGB', (W * 2, (H + 28) * 2), 'white')
    d = ImageDraw.Draw(sheet)
    for j, f in enumerate(files[i:i + 4]):
        im = Image.open(os.path.join(src, f)).convert('RGB')
        im.thumbnail((W, H))
        x, y = (j % 2) * W, (j // 2) * (H + 28)
        d.rectangle([x, y, x + W, y + 28], fill='#111')
        d.text((x + 8, y + 4), f[:-4], fill='white', font=font)
        sheet.paste(im, (x, y + 28))
    sheet.save(os.path.join(out, f'sheet_{i // 4:03d}.png'))
print(len(files), 'shots ->', (len(files) + 3) // 4, 'sheets')
