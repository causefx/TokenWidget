# Draws Clawd (Claude Code's terminal mascot) from its block-character art as square pixels.
# Each terminal quadrant is half a cell wide and half a cell tall, so it is 1 wide by 2 tall.
import sys
from PIL import Image

ROWS = [  # quadrant grid from " ▐▛███▜▌" / "▝▜█████▛▘" / "  ▘▘ ▝▝"
    "000111111111111000",
    "000110111111011000",
    "011111111111111110",
    "000111111111111000",
    "000010100001010000",
]
BODY = (215, 119, 87)

def sprite(scale, background, pad):
    w, h = len(ROWS[0]), len(ROWS) * 2
    img = Image.new("RGBA", (w + pad * 2, h + pad * 2), background)
    for y, row in enumerate(ROWS):
        for x, c in enumerate(row):
            if c == "1":
                img.putpixel((x + pad, y * 2 + pad), BODY + (255,))
                img.putpixel((x + pad, y * 2 + 1 + pad), BODY + (255,))
    return img.resize((img.width * scale, img.height * scale), Image.NEAREST)

if __name__ == "__main__":
    # Higgsfield reference: 16:9, flat chroma green, character centered and large.
    ref = sprite(40, (0, 177, 64, 255), 0)
    canvas = Image.new("RGBA", (1920, 1080), (0, 177, 64, 255))
    canvas.paste(ref, ((1920 - ref.width) // 2, (1080 - ref.height) // 2 + 60))
    canvas.convert("RGB").save("reference-green.png")
    sprite(8, (0, 0, 0, 0), 2).save("clawd-8x.png")
    print(ref.size)
