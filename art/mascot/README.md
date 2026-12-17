# Clawd's animations

Clawd is Claude Code's terminal mascot (`▐▛███▜▌` / `▝▜█████▛▘` / `▘▘ ▝▝`). TokenWidget shows him
on the taskbar label, in a mood that follows the usage (`MascotRules.Mood` in Core).

## How the art is made

1. `make_reference.py` draws him from the block characters as square pixels (each terminal quadrant
   is 1 wide by 2 tall), orange `rgb(215,119,87)`, centered on flat chroma green: `reference-green.png`.
2. Higgsfield animates each mood from that picture: Seedance 2.5, `omni_reference` mode, the reference
   as both `start_image` and `end_image` (so every loop starts and ends on the same pose), 4 s, 720p,
   16:9, no audio. 28 credits a clip. The clips are in `video/<mood>.mp4`.
3. `extract.py` keys out the green, crops every mood to one box (so Clawd keeps his size and place),
   fills his eyes dark (they are holes, which would turn light on a light taskbar), outlines light
   props, and writes `src/TokenWidget/Assets/Mascot/<mood>.png` (8 frames a row, 96 px tall,
   12 fps, 48 frames) and `mascot.json` (frames, and the "still": the frame that shows the mood best, held when Windows' animation effects are off and in previews; between loops Clawd rests on frame 0).
   `box.json` keeps the crop box: delete it only when every clip is redone.
4. `review.py` writes `out/review.png`: every mood at 40, 50 and 60 px on both taskbar colors.

```
python make_reference.py
python extract.py              # or: python extract.py sweating   (one mood, same box)
python review.py
```

Needs ffmpeg on the PATH and Python with Pillow and numpy.

## Prompts

Every prompt starts with "Retro 2D pixel-art sprite animation, flat and hard-edged, of the orange
blocky pixel creature in the image." and ends with "Locked static camera, no zoom, no camera
movement. The creature stays centered at the same size. Background stays perfectly flat solid
chroma green the whole time. Crisp square pixels only, no gradients, no shading, no shadows, no
glow, no text. Ends in exactly the starting pose for a seamless loop." In between:

| Mood | Shown when | Middle of the prompt |
|---|---|---|
| calm | nothing else applies | Calm idle loop: it gently bobs up and down by one pixel, blinks its two eyes once, and its four little legs shuffle in place. |
| working | a Claude Code session is on a turn (thinking or running a tool) | Busy working loop: its side arms type rapidly up and down as if on a keyboard, its four legs tap quickly, its body bounces with energy, and a few tiny white square pixels pop up above its head like sparks of thought. |
| sweating | a limit at the warning level, Claude Code idle | Nervous loop: it shivers quickly side to side by one pixel, its eye pixels shift to look sideways, and one large light blue pixel-art sweat drop, shaped like a teardrop, appears at the top right corner of its head, slides down its side and disappears, then a second drop does the same. |
| panic | a limit at the critical level, Claude Code idle | Panic loop: it jumps up and down frantically, shakes side to side, waves its side arms, and a red square-pixel exclamation mark flashes above its head. ("no letters" instead of "no text") |
| sleeping | a limit used up, until it resets | Sleeping loop: its eyes close into thin flat lines, its body slowly squashes and stretches as it breathes, and small white square-pixel Z shapes float up from its head and fade, then its eyes open again at the end. (no "no text") |
| confused | the sign-in is missing or expired, or the numbers are lost | Confused loop: it tilts its body left then right, looks around, and a white square-pixel question mark blinks above its head. (no "no text") |
| yourturn | a Claude Code session finished its turn in the last 5 minutes (and none is working or asking) | Your-turn loop: it looks up at the viewer and happily waves one side arm up and down, and a small white square-pixel speech bubble pops up above its head with three dark square dots that appear one at a time, then the bubble disappears and it lowers its arm. ("no letters" instead of "no text") |
| approval | Claude Code waits for you to allow a tool (needs the approval hook) | Asking-permission loop: it hops eagerly on its four little legs and raises one side arm high as if raising a hand to ask, while a small bright yellow square-pixel bell appears above its head and rings, swinging left and right twice, then the bell disappears and it lowers its arm. |
| workingsweating | working, with a limit at the warning level | Busy but nervous working loop: its side arms type rapidly up and down as if on a keyboard, its four legs tap quickly, its body bounces with energy, a few tiny white square pixels pop up just above its head like sparks of thought, and one large light blue pixel-art sweat drop, shaped like a teardrop, appears at the top right corner of its head, slides down its side and disappears. The first frame shows only the plain creature with no drop and no sparks. Its eyes stay plain dark holes the whole time. |
| workingpanic | working, with a limit at the critical level | Frantic working loop: its side arms type furiously fast up and down as if on a keyboard, its body shakes side to side, its four legs tap quickly, and a red square-pixel exclamation mark flashes above its head. ("no letters" instead of "no text") |
| yourturnsweating | your turn, with a limit at the warning level | Nervous your-turn loop: it looks up at the viewer and waves one side arm up and down, and a small white square-pixel speech bubble, no wider than its body, pops up directly above the middle of its head with three dark square dots that appear one at a time, while one large light blue pixel-art sweat drop, shaped like a teardrop, appears at the top right corner of its head, slides down its side and disappears; then the bubble disappears and it lowers its arm. The first frame shows only the plain creature with no drop and no bubble. Its eyes stay plain dark holes the whole time. ("no letters" instead of "no text") |
| yourturnpanic | your turn, with a limit at the critical level | Urgent your-turn loop: it hops up and down, looks up at the viewer and waves one side arm quickly, and a small white square-pixel speech bubble, no wider than its body, pops up directly above the middle of its head with a red square-pixel exclamation mark inside that flashes, then the bubble disappears and it lowers its arm. The first frame shows only the plain creature with no bubble. Its eyes stay plain dark holes the whole time. ("no letters" instead of "no text") |

The box was widened on the right (874 to 904) for approval's bell, which makes the sprites 89 px wide;
its widest swings (4 frames) still lose the tip of the bell.

The combined moods' first takes (`video/<mood>-take1.mp4`) went wrong in ways to prompt against: working
and sweating without the sparks read as plain sweating; a speech bubble "above its head" landed off to
the right, outside the box (hence "no wider than its body, directly above the middle of its head");
and one take opened with the drop already out and white glints in the eyes (hence the first-frame and
eye sentences). yourturnsweating still ends with the drop on his side, which goes when the loop wraps.

The first sweating take, with "two small light blue square pixel sweat drops fall from the top of
its head", drew crosses that read as sparkles; the teardrop prompt above replaced it.
