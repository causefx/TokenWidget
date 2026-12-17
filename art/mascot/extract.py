# Turns the Higgsfield clips in video/<state>.mp4 into the sprite sheets the app ships
# (src/TokenWidget/Assets/Mascot/<state>.png) and review images in out/.
#
# Each clip starts and ends on the reference pose, so its last frame is dropped to loop cleanly.
# The green background is keyed out by unmixing it from each pixel. Every state is cropped to the
# same box, so the mascot keeps its size and place when the state changes.
#
#   python extract.py            all states
#   python extract.py calm panic some
import json, subprocess, sys
from pathlib import Path
import numpy as np
from PIL import Image

HERE = Path(__file__).parent
STATES = ["calm", "working", "sweating", "panic", "sleeping", "confused", "yourturn", "approval",
          "workingsweating", "workingpanic", "yourturnsweating", "yourturnpanic"]
FPS = 12              # frames kept per second of video
HEIGHT = 96           # sprite height in pixels: the label is about 40 epx tall, so this covers 225 %
COLUMNS = 8           # frames per row in a sheet
BODY = 0.5            # share of the sprite height the calm pose takes
BELOW = 40            # source pixels under the feet where falling props fade out
# The frame that shows each state best (held when animations are off); unlisted states take the frame
# furthest from the start pose. yourturn: the bubble with its three dots; approval: the bell held up;
# the combined moods: the working sparks or the bubble together with the drop or the red mark.
STILL = {"calm": 0, "working": 33, "yourturn": 34, "approval": 20,
         "workingsweating": 33, "workingpanic": 39, "yourturnsweating": 16, "yourturnpanic": 37}
SHIP = HERE.parent.parent / "src" / "TokenWidget" / "Assets" / "Mascot"
OUT = HERE / "out"

def frames(state):
    """The clip's frames as float RGB arrays, FPS per second, without the closing frame."""
    probe = subprocess.run(["ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height",
                            "-of", "json", str(HERE / "video" / f"{state}.mp4")], capture_output=True, check=True)
    s = json.loads(probe.stdout)["streams"][0]
    w, h = s["width"], s["height"]
    raw = subprocess.run(["ffmpeg", "-v", "error", "-i", str(HERE / "video" / f"{state}.mp4"), "-vf", f"fps={FPS}",
                          "-f", "rawvideo", "-pix_fmt", "rgb24", "-"], capture_output=True, check=True).stdout
    all_frames = np.frombuffer(raw, np.uint8).reshape(-1, h, w, 3).astype(np.float32)
    return all_frames[:-1]

def key(rgb):
    """RGBA, straight alpha: the background green unmixed from every pixel."""
    corners = np.concatenate([rgb[:8, :8].reshape(-1, 3), rgb[:8, -8:].reshape(-1, 3), rgb[-8:, :8].reshape(-1, 3), rgb[-8:, -8:].reshape(-1, 3)])
    bg = np.median(corners, axis=0)
    green = rgb[..., 1] - np.maximum(rgb[..., 0], rgb[..., 2])
    bg_green = bg[1] - max(bg[0], bg[2])
    # Fully the mascot up to a little green, fully background near the background's own green.
    alpha = np.clip(1 - (green - 12) / (bg_green * 0.8 - 12), 0, 1)
    alpha[alpha < 0.04] = 0
    a = alpha[..., None]
    color = np.where(a > 0, (rgb - (1 - a) * bg) / np.maximum(a, 1e-3), 0)
    color = np.clip(color, 0, 255)
    # Any green left in an edge pixel is spill: hold green to the brighter of red and blue.
    color[..., 1] = np.minimum(color[..., 1], np.maximum(color[..., 0], color[..., 2]) + 8)
    return np.concatenate([color, alpha[..., None] * 255], axis=-1)

def fill_eyes(img):
    """Clawd's eyes are holes in its body. In the terminal they show the dark background; on a light
    taskbar they would turn light, so every hole the outside can't reach is filled with near black."""
    a = np.asarray(img).astype(np.float32)
    h, w = a.shape[:2]
    open_ = a[..., 3] < 230
    outside = np.zeros_like(open_)
    todo = [(y, x) for y in range(h) for x in (0, w - 1)] + [(y, x) for x in range(w) for y in (0, h - 1)]
    while todo:
        y, x = todo.pop()
        if not (0 <= y < h and 0 <= x < w) or outside[y, x] or not open_[y, x]: continue
        outside[y, x] = True
        todo += [(y + 1, x), (y - 1, x), (y, x + 1), (y, x - 1)]
    hole = open_ & ~outside
    # The hole and its soft edge: near black under whatever is there.
    near = hole.copy()
    for dy in (-1, 0, 1):
        for dx in (-1, 0, 1):
            near |= np.roll(np.roll(hole, dy, 0), dx, 1)
    near &= ~outside | hole
    top = a[..., 3:4] / 255
    dark = np.array([28, 24, 22], np.float32)
    filled = a.copy()
    filled[..., :3] = a[..., :3] * top + dark * (1 - top)
    filled[..., 3] = 255
    # Deep in a hole, keyed leftovers are only noise (olive smears): plain dark there.
    filled[hole & (a[..., 3] < 200), :3] = dark
    a[near] = filled[near]
    return Image.fromarray(a.round().clip(0, 255).astype(np.uint8), "RGBA")

def outline(img):
    """A thin dark edge around light props (white Z and ?, light blue drops), which would vanish on
    a light taskbar. Clawd's orange is dark enough on both taskbars and gets none."""
    a = np.asarray(img).astype(np.float32)
    luma = a[..., 0] * 0.3 + a[..., 1] * 0.59 + a[..., 2] * 0.11
    light = (a[..., 3] > 128) & (luma > 175)
    # A prop is a few pixels; a lone light pixel is a keying speck and gets no edge.
    count = sum(np.roll(np.roll(light, dy, 0), dx, 1).astype(np.int32) for dy in (-1, 0, 1) for dx in (-1, 0, 1))
    light &= count >= 3
    near = np.zeros_like(light)
    for dy in (-1, 0, 1):
        for dx in (-1, 0, 1):
            near |= np.roll(np.roll(light, dy, 0), dx, 1)
    edge = near & (a[..., 3] < 128)
    under = np.array([40, 40, 40, 150], np.float32)
    # The edge goes under what is already there: "over" with the existing pixel on top.
    top_a = a[..., 3:4] / 255
    mixed = a.copy()
    mixed[..., :3] = a[..., :3] * top_a + under[:3] * (1 - top_a)
    mixed[..., 3] = a[..., 3] + under[3] * (1 - top_a[..., 0])
    a[edge] = mixed[edge]
    return Image.fromarray(a.round().clip(0, 255).astype(np.uint8), "RGBA")

def bbox(rgba):
    ys, xs = np.nonzero(rgba[..., 3] > 128)
    return (xs.min(), ys.min(), xs.max() + 1, ys.max() + 1) if len(xs) else None

def main(states):
    keyed = {s: [key(f) for f in frames(s)] for s in states}
    # One box for every state, so switching states never jumps: the calm pose sits on its bottom
    # edge and takes BODY of its height, the rest is headroom for jumps and props (a prop that flies
    # higher is cut). Kept in box.json so a partial run uses the same box.
    box_file = HERE / "box.json"
    if box_file.exists():
        box = json.loads(box_file.read_text())
    else:
        calm = [b for b in map(bbox, keyed.get("calm") or [key(f) for f in frames("calm")]) if b]
        top, bottom = min(b[1] for b in calm), max(b[3] for b in calm) + BELOW
        boxes = [b for fs in keyed.values() for b in map(bbox, fs) if b]
        h, w = next(iter(keyed.values()))[0].shape[:2]
        left, right = max(0, min(b[0] for b in boxes) - 6), min(w, max(b[2] for b in boxes) + 6)
        height = round((bottom - top) / BODY)
        box = [int(left), int(max(0, bottom - height)), int(right), int(bottom)]
        box_file.write_text(json.dumps(box))
    width = round(HEIGHT * (box[2] - box[0]) / (box[3] - box[1]))
    # Under the feet everything fades out, so a drop that falls off leaves softly instead of being cut.
    feet = box[3] - BELOW
    fade = np.clip(1 - (np.arange(box[1], box[3]) - feet) / BELOW, 0, 1)[:, None]
    SHIP.mkdir(parents=True, exist_ok=True)
    OUT.mkdir(exist_ok=True)
    manifest = {}
    for state, fs in keyed.items():
        sprites = []
        for f in fs:
            crop = f[box[1]:box[3], box[0]:box[2]].copy()
            crop[..., 3] *= fade
            img = Image.fromarray(crop.round().astype(np.uint8), "RGBA")
            sprites.append(outline(fill_eyes(img.resize((width, HEIGHT), Image.LANCZOS))))
        rows = -(-len(sprites) // COLUMNS)
        sheet = Image.new("RGBA", (width * COLUMNS, HEIGHT * rows), (0, 0, 0, 0))
        for i, s in enumerate(sprites):
            sheet.paste(s, ((i % COLUMNS) * width, (i // COLUMNS) * HEIGHT))
        sheet.save(SHIP / f"{state}.png", optimize=True)
        start = np.asarray(sprites[0]).astype(np.float32)
        far = max(range(len(sprites)), key=lambda i: np.abs(np.asarray(sprites[i]).astype(np.float32) - start).sum())
        manifest[state] = {"frames": len(sprites), "still": STILL.get(state, far)}
        # Review: the loop at taskbar size on Windows 11's dark and light taskbars, plus large.
        for name, bg in (("dark", (32, 32, 32)), ("light", (238, 238, 238))):
            small = [Image.alpha_composite(Image.new("RGBA", (width * 2, HEIGHT * 2), bg + (255,)), s.resize((width * 2, HEIGHT * 2), Image.LANCZOS)).convert("P", palette=Image.ADAPTIVE) for s in sprites]
            small[0].save(OUT / f"{state}-{name}.gif", save_all=True, append_images=small[1:], duration=1000 // FPS, loop=0, disposal=2)
    meta = {"fps": FPS, "width": width, "height": HEIGHT, "columns": COLUMNS, "states": manifest}
    old = json.loads((SHIP / "mascot.json").read_text()) if (SHIP / "mascot.json").exists() else {}
    if old.get("width") == width: meta["states"] = {**old.get("states", {}), **manifest}
    (SHIP / "mascot.json").write_text(json.dumps(meta, indent=2) + "\n")
    print(json.dumps(meta))

if __name__ == "__main__":
    main(sys.argv[1:] or STATES)
