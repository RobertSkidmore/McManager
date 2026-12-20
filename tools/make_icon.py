"""Draws the McManager app icon: two white server units with green status lights on a near-black tile.

Same mark as the Android app's launcher icon (McManager.Android/app/src/main/res/drawable/ic_launcher_fg.xml),
chosen by the user on 2026-11-17 for the desktop too. Clean design colors: tile #0A0A0A, units white,
status lights #16A34A.

Writes McManager.App/Assets/app.ico (all Windows sizes, BMP frames because WPF can't decode PNG-compressed
icon frames), icon256.png, app.svg, and the copy in Published/ that the Start-menu shortcut uses.

Run: python McManager/tools/make_icon.py
"""
from pathlib import Path
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[1] / "McManager.App" / "Assets"
S = 1024            # master canvas (64-unit design grid x 16)
U = S / 64

TILE = (0x0A, 0x0A, 0x0A)
WHITE = (0xFF, 0xFF, 0xFF)
GREEN = (0x16, 0xA3, 0x4A)

# The shortcut points at this file (not the .exe), and Windows caches icons by path: a new name per icon design.
ICON_COPY = "McManager-icon-clean.ico"


def u(*v):
    return [round(x * U) for x in v]


def draw():
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle(u(0, 0, 64, 64), radius=round(14 * U), fill=TILE + (255,))
    # Phone glyph (108-unit adaptive icon: units x32-76, y38-54 / y58-74) moved to the middle of the 64 grid.
    for y in (14, 34):
        d.rounded_rectangle(u(10, y, 54, y + 16), radius=round(4 * U), fill=WHITE + (255,))
        d.rectangle(u(18, y + 6, 21, y + 10), fill=TILE + (255,))          # drive slot
        cx, cy, r = 44 * U, (y + 8) * U, 2.4 * U                            # status light (a touch bigger than the phone's, for 16 px)
        d.ellipse((cx - r, cy - r, cx + r, cy + r), fill=GREEN + (255,))
    return img


SVG = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64" width="512" height="512">
  <title>McManager</title>
  <rect width="64" height="64" rx="14" fill="#0A0A0A"/>
  <rect x="10" y="14" width="44" height="16" rx="4" fill="#FFFFFF"/><rect x="10" y="34" width="44" height="16" rx="4" fill="#FFFFFF"/>
  <rect x="18" y="20" width="3" height="4" fill="#0A0A0A"/><rect x="18" y="40" width="3" height="4" fill="#0A0A0A"/>
  <circle cx="44" cy="22" r="2.4" fill="#16A34A"/><circle cx="44" cy="42" r="2.4" fill="#16A34A"/>
</svg>
"""

if __name__ == "__main__":
    master = draw()
    master.resize((256, 256), Image.LANCZOS).save(ROOT / "icon256.png")
    sizes = [256, 128, 64, 48, 40, 32, 24, 20, 16]
    frames = [master.resize((n, n), Image.LANCZOS) for n in sizes]
    frames[0].save(ROOT / "app.ico", format="ICO", sizes=[f.size for f in frames],
                   append_images=frames[1:], bitmap_format="bmp")
    (ROOT / "app.svg").write_text(SVG, encoding="utf-8")
    published = ROOT.parents[1] / "Published"
    if published.exists():
        (published / ICON_COPY).write_bytes((ROOT / "app.ico").read_bytes())
    master.resize((512, 512), Image.LANCZOS).save(Path(__file__).with_name("icon-preview.png"))
    print("wrote", ROOT / "app.ico", "and icon256.png, app.svg,", ICON_COPY)
