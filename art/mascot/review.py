# One image to look at, at the sizes the taskbar really uses: per state, the still frame at
# 100 %, 125 % and 150 % (40, 50, 60 px) and five frames of the loop at 100 %, on the dark and the
# light taskbar. Downscaled with a box filter like the app; the sheet is then doubled, pixel for pixel.
import json
from pathlib import Path
from PIL import Image
SHIP = Path(__file__).parent.parent.parent / "src" / "TokenWidget" / "Assets" / "Mascot"
meta = json.loads((SHIP / "mascot.json").read_text())
w, h, cols = meta["width"], meta["height"], meta["columns"]
def frame(sheet, i): return sheet.crop(((i % cols) * w, (i // cols) * h, (i % cols + 1) * w, (i // cols + 1) * h))
def at(img, px): return img.resize((round(w * px / h), px), Image.BOX)
cell = 64
rows = list(meta["states"].items())
out = Image.new("RGBA", (2 * 8 * cell, len(rows) * cell), (0, 0, 0, 255))
for r, (state, info) in enumerate(rows):
    sheet = Image.open(SHIP / f"{state}.png")
    picks = [at(frame(sheet, info["still"]), px) for px in (40, 50, 60)] + [at(frame(sheet, i), 40) for i in range(0, 48, 10)]
    for half, bg in ((0, (32, 32, 32)), (1, (238, 238, 238))):
        for c, img in enumerate(picks):
            tile = Image.new("RGBA", (cell, cell), bg + (255,))
            tile.alpha_composite(img, ((cell - img.width) // 2, (cell - img.height) // 2))
            out.paste(tile, ((half * 8 + c) * cell, r * cell))
out.resize((out.width * 2, out.height * 2), Image.NEAREST).save(Path(__file__).parent / "out" / "review.png")
