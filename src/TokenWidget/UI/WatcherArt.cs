using TokenWidget.Core.Activity;

namespace TokenWidget.UI;

internal enum WatcherStyle { Frost, Neon }

/// How near the edge of the screen the pointer opens the cards. A narrower zone leaves more of the
/// screen clickable; once open, the cards hold over a wider one so the pointer need not stay pinned.
internal enum WatcherZone { Minimal, Narrow, Medium, Wide }

/// The agent watchers' look, from Settings > Agent watchers. Scale is the size picked there; every
/// measure below is in epx and takes the screen's scale on top.
internal sealed record WatcherLook(WatcherStyle Style, bool Detailed, WatcherTitles Titles, bool LeftSide, float Scale, WatcherZone Zone, bool Dock, bool Animations)
{
    public static readonly WatcherLook Default = new(WatcherStyle.Frost, true, WatcherTitles.BranchFirst, false, 1.1f, WatcherZone.Minimal, true, true);

    public static WatcherLook Current
    {
        get
        {
            var prefs = Prefs.Current;
            return new WatcherLook(
                prefs.WatcherStyle == "neon" ? WatcherStyle.Neon : WatcherStyle.Frost,
                prefs.WatchersDetailed,
                prefs.WatcherTitles switch { "project" => WatcherTitles.ProjectAndBranch, "title" => WatcherTitles.SessionTitle, _ => WatcherTitles.BranchFirst },
                prefs.WatchersLeft,
                (float)Math.Clamp(prefs.WatcherScale, 0.8, 1.6),
                prefs.WatcherZone switch { "narrow" => WatcherZone.Narrow, "medium" => WatcherZone.Medium, "wide" => WatcherZone.Wide, _ => WatcherZone.Minimal },
                prefs.WatcherDock,
                prefs.WatcherAnimations);
        }
    }

    /// The zone that opens the cards, from the edge inward. Once open, they stay so for a pointer anywhere on them.
    public float EnterWidth => Scale * Zone switch { WatcherZone.Narrow => 40, WatcherZone.Medium => 80, WatcherZone.Wide => 130, _ => 18 };
}

/// A session on the strip, with its account's color once several accounts run (a dot before its title).
/// AccountColors: every account's, for a subagent that runs on another one than its session.
internal readonly record struct WatcherCard(WatchedSession Session, uint? AccountColor = null, IReadOnlyDictionary<string, uint>? AccountColors = null);

/// One card in one frame. Proximity: 0 the small bar at rest, 0.75 open, 1 the card under the pointer.
/// Stretch: the bar's width while it nudges (1: at rest). Glow and Breath: 0 to 1 through their pulses.
internal readonly record struct WatcherPose(float Proximity, float Stretch = 1, float Glow = 0.5f, float Breath = 1);

internal readonly record struct WatcherBox(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public bool Has(float x, float y) => x >= X && x < Right && y >= Y && y < Bottom;
}

/// The list of a session's subagents beside its card: the rows there is room for, how many are left
/// out, and its window in pixels (the panel and the unseen margin around it).
internal sealed record WatcherList(IReadOnlyList<SubagentRow> Rows, int More, int Width, int Height)
{
    public bool Same(WatcherList? other) => other is not null && (More, Width, Height) == (other.More, other.Width, other.Height) && Rows.SequenceEqual(other.Rows);
}

/// Draws the agent watchers: each session a small colored bar at the edge of the screen that opens
/// into a card (TokenEater's SessionTraitView, drawn with GDI+ like the taskbar label). The overlay,
/// the preview in Settings and the snapshots all draw through here.
///
/// The cards are dark in both themes and the state colors are TokenEater's, apart from the usage
/// colors: a watcher says what a session does, not how full a limit is.
internal static class WatcherArt
{
    /// Between two watchers, above and below the stack, from the edge, and the slack around what takes the pointer (epx).
    public const float Spacing = 4, PadV = 12, PadEdge = 8, Tolerance = 6;
    /// A bar at rest, an open card, and the card under the pointer (epx, before Scale).
    /// DockMore: how much further open the pointer makes the nearest card.
    public const float BarWidth = 5, BarHeight = 22, CardWidth = 185, CardHeight = 46, OpenProximity = 0.75f, DockMore = 0.12f;
    /// The marks beside a watcher, one per subagent at work: never more than this many (the card has the
    /// count), and as far from it as this, open and at rest (before Scale).
    public const int MaxMarks = 4;
    public const float MarksReach = 7.5f, MarksRest = 5.5f;

    /// The list of a card's subagents, before Scale: how narrow and how wide it gets, the space inside
    /// it, a row's title and state line, the space between rows, and how far a nested one is set in.
    public const float ListMin = 150, ListMax = 330, ListPadH = 10, ListPadV = 9, RowTitle = 15, RowState = 13, RowGap = 9, RowNest = 12;
    /// Around the list's panel, in epx: unseen, but it takes the pointer, and the glow needs the room.
    /// ListAway: from the marks to the panel.
    public const float ListMargin = 10, ListAway = 8;

    private const string Mono = "Cascadia Mono, Cascadia Code, Consolas";
    private const string Icons = "Segoe Fluent Icons, Segoe MDL2 Assets";

    /// A state's color (0xRRGGBB). Done is green and needs you amber, yellower than the orange of
    /// working, so the two never read as one at the corner of the eye. Neon: the same hues, saturated.
    public static uint Color(WatcherStatus status, WatcherStyle style) => style == WatcherStyle.Neon
        ? status switch
        {
            WatcherStatus.Done => 0x33FF8Cu,
            WatcherStatus.NeedsYou => 0xFFDB1A,
            WatcherStatus.Executing => 0x4D80FF,
            WatcherStatus.Subagent => 0x1AFFFF,
            WatcherStatus.Compacting => 0x808099,
            _ => 0xFF8C1A,
        }
        : status switch
        {
            WatcherStatus.Done => 0x4DC785u,
            WatcherStatus.NeedsYou => 0xFFCC47,
            WatcherStatus.Executing => 0x6194F2,
            WatcherStatus.Subagent => 0x40D9D9,
            WatcherStatus.Compacting => 0x8C8C99,
            _ => 0xF29E38,
        };

    /// The strip's window in pixels for a number of watchers: as wide as an open card with its
    /// subagents' marks beside it, and as tall as the stack with every card fully open, whichever of
    /// them it opens around (Rects' shift), so nothing is ever cut. An even height, so that its middle
    /// stays on the same spot of the screen when the next session makes it taller.
    public static (int Width, int Height) Box(int count, WatcherLook look, float dpi)
    {
        var s = look.Scale * dpi;
        var more = Math.Max(0, count - 1);
        return ((int)MathF.Ceiling(MathF.Max(200 * dpi, (CardWidth + MarksReach) * s + (PadEdge + 4) * dpi)),
            2 * (int)MathF.Ceiling((count * CardHeight * s + more * (CardHeight - BarHeight) * s + more * Spacing * dpi) / 2 + (PadV + Tolerance) * dpi));
    }

    /// How many watchers fit a screen this tall.
    public static int Fits(float height, WatcherLook look, float dpi) =>
        Math.Max(1, (int)((height - 2 * (PadV + Tolerance) * dpi + Spacing * dpi) / (CardHeight * look.Scale * dpi + Spacing * dpi)));

    /// Where each watcher lies in the box: stacked around its middle, against the docked edge. shift:
    /// how far down from there, for a strip that opens around one of its bars (WatcherHover.Shift).
    public static WatcherBox[] Rects(IReadOnlyList<WatcherPose> poses, WatcherLook look, float dpi, int width, int height, float shift = 0)
    {
        var s = look.Scale * dpi;
        var rects = new WatcherBox[poses.Count];
        var total = Math.Max(0, poses.Count - 1) * Spacing * dpi;
        foreach (var pose in poses) total += Lerp(BarHeight, CardHeight, pose.Proximity) * s;
        var y = (height - total) / 2 + shift;
        for (var i = 0; i < poses.Count; i++)
        {
            var p = poses[i].Proximity;
            var w = Lerp(BarWidth, CardWidth, p) * s;
            var h = Lerp(BarHeight, CardHeight, p) * s;
            // A bar at rest stretches from the edge while it nudges.
            if (p < 0.15f) w *= poses[i].Stretch;
            rects[i] = new WatcherBox(look.LeftSide ? PadEdge * dpi : width - PadEdge * dpi - w, y, w, h);
            y += h + Spacing * dpi;
        }
        return rects;
    }

    /// The marks for a session's subagents: small bars in a column on the watcher's inner side, level
    /// with its middle, one each. They stand apart from the bar, whose color stays the session's own.
    public static WatcherBox[] Marks(WatcherBox r, float proximity, int subagents, WatcherLook look, float dpi)
    {
        var marks = new WatcherBox[Math.Min(subagents, MaxMarks)];
        var s = look.Scale * dpi;
        float w = Lerp(3.5f, 4.5f, proximity) * s, h = Lerp(3.75f, 7.5f, proximity) * s, gap = Lerp(1.5f, 2.5f, proximity) * s, away = Lerp(2, 3, proximity) * s;
        var x = look.LeftSide ? r.Right + away : r.X - away - w;
        var y = r.Y + (r.Height - marks.Length * h - (marks.Length - 1) * gap) / 2;
        for (var i = 0; i < marks.Length; i++) marks[i] = new WatcherBox(x, y + i * (h + gap), w, h);
        return marks;
    }

    /// The watcher the pointer is on: closed, near the edge and level with a bar, which opens the strip;
    /// open, anywhere on a card, which keeps it so. Null: none.
    public static int? Under(float x, float y, bool open, IReadOnlyList<WatcherCard> cards, IReadOnlyList<WatcherBox> rects, WatcherLook look, float dpi, int width)
    {
        for (var i = 0; i < rects.Count && i < cards.Count; i++)
        {
            // The first one that goes this far down: no hairline between two to fall through.
            var r = Reach(i, open, cards, rects, look, dpi, width);
            if (y < r.Bottom) return (i > 0 || y >= r.Y) && x >= r.X && x < r.Right ? i : null;
        }
        return null;
    }

    /// What belongs to a watcher for the pointer: halfway to its neighbors and, closed, the zone by the
    /// edge, at least as far as the marks reach; open, from the edge to its inner side and past its
    /// subagents' marks, where their list begins. That is as wide as the pointer makes a card, so it may
    /// move along their ends and be ahead of them as they open.
    private static WatcherBox Reach(int index, bool open, IReadOnlyList<WatcherCard> cards, IReadOnlyList<WatcherBox> rects, WatcherLook look, float dpi, int width)
    {
        var (r, s) = (rects[index], look.Scale * dpi);
        var marks = cards[index].Session.Subagents.Count > 0;
        var across = MathF.Min(width, open
            ? MathF.Max(look.LeftSide ? r.Right : width - r.X, PadEdge * dpi + Lerp(BarWidth, CardWidth, OpenProximity + (look.Dock ? DockMore : 0)) * s) + (marks ? MarksReach * s : 0)
            : MathF.Max(look.EnterWidth * dpi, marks ? PadEdge * dpi + (BarWidth + MarksRest) * s : 0));
        var above = (index == 0 ? Tolerance : Spacing / 2) * dpi;
        var below = (index == rects.Count - 1 ? Tolerance : Spacing / 2) * dpi;
        return new(look.LeftSide ? 0 : width - across, r.Y - above, across, r.Height + above + below);
    }

    /// From the middle of one open card to the next, in pixels.
    public static float Pitch(WatcherLook look, float dpi) => (Lerp(BarHeight, CardHeight, OpenProximity) * look.Scale + Spacing) * dpi;

    /// How open each watcher of the open strip should be for a pointer level with this one, counted from
    /// the first (1.5: between the second and the third). TokenEater's dock: all open alike, the nearest
    /// a little more.
    public static float[] Proximities(int count, float level, WatcherLook look, float dpi)
    {
        var result = new float[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = OpenProximity;
            if (!look.Dock) continue;
            var away = MathF.Abs(i - level) * Pitch(look, dpi);
            var range = 120 * dpi;
            if (away < range) result[i] += DockMore * (1 + MathF.Cos(away / range * MathF.PI)) / 2;
        }
        return result;
    }

    /// The strip: every watcher in its pose, over what takes the pointer (Under). That is filled with
    /// alpha 1, unseen, which is what makes a layered window take clicks there and let them through
    /// everywhere else.
    public static WatcherBox[] Draw(PixelCanvas canvas, IReadOnlyList<WatcherCard> cards, IReadOnlyList<WatcherPose> poses, WatcherLook look, float dpi, bool open, float shift = 0)
    {
        canvas.Clear(0);
        var rects = Rects(poses, look, dpi, canvas.Width, canvas.Height, shift);
        if (cards.Count == 0) return rects;
        var end = 0f;
        for (var i = 0; i < cards.Count; i++)
        {
            // In whole pixels, each from where the last one ended: a part of one at this alpha would come
            // out as none, a hole between two cards.
            var reach = Reach(i, open, cards, rects, look, dpi, canvas.Width);
            var (x, y) = (MathF.Floor(reach.X), i == 0 ? MathF.Floor(reach.Y) : end);
            end = MathF.Ceiling(reach.Bottom);
            canvas.FillRoundRect(x, y, MathF.Ceiling(reach.Right) - x, end - y, 0, 0x01000000);
        }
        for (var i = 0; i < cards.Count; i++) Card(canvas, cards[i], poses[i], rects[i], look, dpi);
        return rects;
    }

    private static void Card(PixelCanvas canvas, WatcherCard card, WatcherPose pose, WatcherBox r, WatcherLook look, float dpi)
    {
        var session = card.Session;
        var p = Math.Clamp(pose.Proximity, 0, 1);
        var s = look.Scale * dpi;
        var neon = look.Style == WatcherStyle.Neon;
        var status = Watchers.Status(session.State, look.Detailed);
        var color = Color(status, look.Style);
        var material = Math.Clamp((p - 0.15f) / 0.5f, 0, 1);
        var ink = Math.Clamp((p - 0.35f) / 0.3f, 0, 1);
        var radius = Lerp(2.5f, 10, p) * dpi;
        // Detailed, a session waiting for you still glows; simple, only one at work does.
        var active = look.Detailed
            ? session.State is SessionState.Thinking or SessionState.ToolExec or SessionState.Waiting or SessionState.Subagent
            : session.State.IsWorking();

        // The bar at rest, glowing while its session is active. It fades as the card opens over it.
        var rest = (1 - material) * (neon ? 0.9f : 0.85f);
        if (rest > 0)
        {
            if (active && p < 0.3f)
            {
                var (low, high, near, far) = neon ? (0.3f, 0.9f, 5f, 12f) : (0.2f, 0.7f, 3f, 8f);
                var reach = Lerp(near, far, pose.Glow) * dpi;
                var strength = Lerp(low, high, pose.Glow) * (1 - material);
                for (var layer = 4; layer >= 1; layer--)
                {
                    var grow = reach * layer / 4;
                    canvas.FillRoundRect(r.X - grow, r.Y - grow, r.Width + 2 * grow, r.Height + 2 * grow, radius + grow, Argb(color, strength * 0.16f));
                }
            }
            canvas.FillRoundRect(r.X, r.Y, r.Width, r.Height, radius, Argb(color, rest));
        }

        if (material > 0)
        {
            if (neon)
                for (var layer = 3; layer >= 1; layer--)
                {
                    var grow = 2.5f * layer * dpi;
                    canvas.FillRoundRect(r.X - grow, r.Y - grow, r.Width + 2 * grow, r.Height + 2 * grow, radius + grow, Argb(color, p * 0.07f * material));
                }
            canvas.FillRoundRect(r.X, r.Y, r.Width, r.Height, radius, Argb(0x0B0B0D, (neon ? 0.9f : 0.8f) * material));
            if (neon) canvas.StrokeRoundRect(r.X + 0.75f * dpi, r.Y + 0.75f * dpi, r.Width - 1.5f * dpi, r.Height - 1.5f * dpi, radius, 1.5f * dpi, Argb(color, 0.8f * material));
            else if (p > 0.3f) canvas.StrokeRoundRect(r.X + 0.5f * dpi, r.Y + 0.5f * dpi, r.Width - dpi, r.Height - dpi, radius, dpi, Argb(color, 0.3f * material));
        }

        // The subagents beside it, steady while the bar glows: theirs is one color, whatever the session
        // does. A thin dark rim keeps them readable on a light desktop and in the bar's glow.
        var helper = Color(WatcherStatus.Subagent, look.Style);
        foreach (var mark in Marks(r, p, session.Subagents.Count, look, dpi))
        {
            var rim = 0.75f * dpi;
            canvas.FillRoundRect(mark.X - rim, mark.Y - rim, mark.Width + 2 * rim, mark.Height + 2 * rim, mark.Width / 2 + rim, Argb(0x0B0B0D, 0.5f));
            canvas.FillRoundRect(mark.X, mark.Y, mark.Width, mark.Height, mark.Width / 2, Argb(helper, 1));
        }

        var padH = Lerp(0, 10, p) * s;
        var padV = Lerp(2, 8, p) * s;
        float textLeft = r.X + padH, textRight = r.Right - padH;
        var fraction = (float?)session.ContextFraction;

        if (!neon)
        {
            // The bar inside the card: dim to its full height, bright from the bottom up to how full
            // the context is. With no answer yet it is bright all the way, so the color still reads.
            var barW = MathF.Min(Lerp(BarWidth, 3, p) * s * (p < 0.15f ? pose.Stretch : 1), r.Width);
            var barH = r.Height - 2 * padV;
            var barX = look.LeftSide ? r.Right - padH - barW : r.X + padH;
            var barR = Lerp(2.5f, 1.5f, p) * dpi;
            var bright = session.State == SessionState.Thinking ? Lerp(0.65f, 1, pose.Breath) : 0.9f;
            if (fraction is { } full)
            {
                canvas.FillRoundRect(barX, r.Y + padV, barW, barH, barR, Argb(color, 0.22f));
                canvas.FillRoundRect(barX, r.Y + padV + barH * (1 - full), barW, barH * full, barR, Argb(color, bright));
            }
            else canvas.FillRoundRect(barX, r.Y + padV, barW, barH, barR, Argb(color, bright));
            if (look.LeftSide) textRight = barX - 8 * dpi;
            else textLeft = barX + barW + 8 * dpi;
        }
        else if (fraction is > 0 and var full)
        {
            // Neon shows the context as a thin strip along the card's bottom.
            var strip = (r.Width - 4 * dpi) * full;
            canvas.FillRoundRect(r.X + 2 * dpi, r.Bottom - 2.5f * dpi, strip, 1.5f * dpi, 0, Argb(color, Math.Clamp(p, 0.4f, 1)));
        }

        var source = session.Source != SessionSource.Unknown && p > 0.5f;
        if (source)
        {
            // How it runs, in the corner by the edge: a terminal, or an editor's extension.
            var size = 9 * s;
            var fade = Math.Clamp((p - 0.5f) / 0.3f, 0, 1) * 0.4f;
            var x = look.LeftSide ? r.X + 8 * s : r.Right - 8 * s - size;
            canvas.Text(session.Source == SessionSource.Editor ? "\uE943" : "\uE756", x, r.Bottom - 4 * s - size, size, size, size, TextWeight.Regular, Argb(0xFFFFFF, fade), 1, Icons);
        }

        if (ink <= 0 || textRight - textLeft < 8 * dpi) return;
        var family = neon ? Mono : null;
        var (title, detail) = Watchers.Lines(session, look.Titles);
        float titlePx = 11.5f * s, statePx = 9 * s;
        float titleH = titlePx * 1.36f, stateH = statePx * 1.4f;
        var top = r.Y + (r.Height - titleH - stateH - 2 * s) / 2;
        var align = look.LeftSide ? 2 : 0;

        // The title, after the account's dot when several accounts run (on the outer side, docked left).
        var (titleLeft, titleRight) = (textLeft, textRight);
        if (card.AccountColor is { } account)
        {
            var dot = 6 * s;
            var dotX = look.LeftSide ? titleRight - dot : titleLeft;
            if (look.LeftSide) titleRight -= dot + 4 * s;
            else titleLeft += dot + 4 * s;
            canvas.FillRoundRect(dotX, top + (titleH - dot) / 2, dot, dot, dot / 2, Argb(account, ink));
        }
        canvas.Text(title, titleLeft, top, titleRight - titleLeft, titleH, titlePx, TextWeight.Semibold, Argb(0xFFFFFF, ink), align, family, trim: true);

        // The state, the subagents at work, then where it happens, as far as they fit. The icon's
        // corner stays free.
        var (rowLeft, rowRight) = (textLeft, textRight);
        if (source)
        {
            if (look.LeftSide) rowLeft += 14 * s;
            else rowRight -= 14 * s;
        }
        var rowTop = top + titleH + 2 * s;
        var line = Watchers.StateLine(session, look.Detailed);
        float Wide(string text, TextWeight weight) => canvas.Measure(text, statePx, weight, family).Width + dpi;
        var dotW = canvas.Measure("·", statePx, TextWeight.Bold, family).Width + 8 * s;
        var doing = line.Doing?.Label();
        var label = line.Label;
        // Several subagents and what they do: a shorter count when the two leave no room.
        if (doing is not null && line.Short is not null
            && Wide(label, TextWeight.Semibold) + dotW + Wide(doing, TextWeight.Semibold) > rowRight - rowLeft) label = line.Short;
        var used = Wide(label, TextWeight.Semibold);
        var parts = new List<(string Text, float Width, TextWeight Weight, uint Ink)> { (label, used, TextWeight.Semibold, Argb(color, 0.9f * ink)) };
        void Add(string? text, TextWeight weight, uint inkOf, bool whole = false)
        {
            var room = rowRight - rowLeft - used - dotW;
            if (text is null || room < (whole ? Wide(text, weight) : 16 * s)) return;
            var width = MathF.Min(room, Wide(text, weight));
            parts.Add((text, width, weight, inkOf));
            used += dotW + width;
        }
        var helpers = line.Subagents;
        if (helpers is not null && Wide(helpers, TextWeight.Semibold) > rowRight - rowLeft - used - dotW) helpers = line.Short;
        Add(helpers, TextWeight.Semibold, Argb(helper, 0.9f * ink));
        if (line.Doing is { } does) Add(doing, TextWeight.Semibold, Argb(Color(does, look.Style), 0.9f * ink));
        Add(line.Kind, TextWeight.Regular, Argb(0xFFFFFF, 0.55f * ink), whole: doing is not null);
        Add(detail, TextWeight.Regular, Argb(0xFFFFFF, 0.55f * ink));
        if (parts.Count == 1)
        {
            canvas.Text(label, rowLeft, rowTop, rowRight - rowLeft, stateH, statePx, TextWeight.Semibold, parts[0].Ink, align, family, trim: true);
            return;
        }
        var at = look.LeftSide ? rowRight - used : rowLeft;
        for (var i = 0; i < parts.Count; i++)
        {
            if (i > 0)
            {
                canvas.Text("·", at, rowTop, dotW, stateH, statePx, TextWeight.Bold, Argb(0xFFFFFF, 0.3f * ink), 1, family);
                at += dotW;
            }
            canvas.Text(parts[i].Text, at, rowTop, parts[i].Width, stateH, statePx, parts[i].Weight, parts[i].Ink, 0, family, trim: parts[i].Width < Wide(parts[i].Text, parts[i].Weight));
            at += parts[i].Width;
        }
    }

    /// What the list beside a card shows, one row for each subagent at work, and how large its window
    /// is. room: how tall that may be, in pixels. Those there is no room for are counted in a last line.
    public static WatcherList List(WatcherCard card, WatcherLook look, float dpi, float room, DateTimeOffset now)
    {
        var s = look.Scale * dpi;
        var family = look.Style == WatcherStyle.Neon ? Mono : null;
        var all = card.Session.Subagents.Select(a => Watchers.Row(a, look.Detailed, now)).ToList();
        float Tall(int rows, int more) => 2 * (ListMargin * dpi + ListPadV * s) + rows * (RowTitle + RowState) * s + (rows - 1 + (more > 0 ? 1 : 0)) * RowGap * s + (more > 0 ? RowState * s : 0);
        var shown = all.Count;
        while (shown > 1 && Tall(shown, all.Count - shown) > room) shown--;
        var (rows, left) = (all.Take(shown).ToList(), all.Count - shown);

        using var probe = new PixelCanvas(1, 1);
        var widest = rows.Max(r => RowInset(r, s, dpi) + MathF.Max(
            (Dot(card, r) is null ? 0 : 10 * s) + probe.Measure(r.Title, TitlePx * s, TextWeight.Semibold, family).Width,
            probe.Measure(r.Doing, StatePx * s, TextWeight.Semibold, family).Width
            + (r.Detail is null ? 0 : probe.Measure(" · " + r.Detail, StatePx * s, TextWeight.Regular, family).Width + dpi)
            + (r.Time is null ? 0 : probe.Measure(r.Time, StatePx * s, TextWeight.Regular, family).Width + 14 * s)));
        var panel = Math.Clamp(widest + 2 * dpi + 2 * ListPadH * s, ListMin * s, ListMax * s);
        return new WatcherList(rows, left, (int)MathF.Ceiling(panel + 2 * ListMargin * dpi), (int)MathF.Ceiling(Tall(rows.Count, left)));
    }

    private const float TitlePx = 11, StatePx = 9;

    /// From the panel's padding to a row's text: how deep it is nested, its bar, and the space after it.
    private static float RowInset(SubagentRow row, float s, float dpi) => Math.Min(row.Level, 4) * RowNest * s + 3 * s + 8 * dpi;

    /// The color of the account a subagent runs on, when that is not its session's.
    private static uint? Dot(WatcherCard card, SubagentRow row) =>
        row.Account is { } account && card.AccountColors is { } colors && colors.TryGetValue(account, out var color) ? color : null;

    /// Where a list's window goes in the strip's box (it lies outside of it): level with the middle of
    /// its card and past its marks. poses, shift: how the cards stand with the list open.
    public static (float X, float Y) ListAt(int index, IReadOnlyList<WatcherCard> cards, IReadOnlyList<WatcherPose> poses, WatcherList list, WatcherLook look, float dpi, int width, int height, float shift = 0)
    {
        var r = Rects(poses, look, dpi, width, height, shift)[index];
        var marks = Marks(r, poses[index].Proximity, cards[index].Session.Subagents.Count, look, dpi);
        var inner = marks.Length > 0 ? look.LeftSide ? marks[0].Right : marks[0].X : look.LeftSide ? r.Right : r.X;
        return (look.LeftSide ? inner + (ListAway - ListMargin) * dpi : inner - (ListAway - ListMargin) * dpi - list.Width, r.Y + r.Height / 2 - list.Height / 2f);
    }

    /// Whether a point of the list's window is on its panel, not on the unseen margin around it.
    public static bool OnPanel(WatcherList list, float dpi, float x, float y) =>
        new WatcherBox(ListMargin * dpi, ListMargin * dpi, list.Width - 2 * ListMargin * dpi, list.Height - 2 * ListMargin * dpi).Has(x, y);

    /// The row at a point of the list's window: each reaches halfway to the next one, so there is no gap
    /// between two. Null: none, or the line that counts the rest.
    public static int? RowAt(WatcherList list, WatcherLook look, float dpi, float x, float y)
    {
        var row = MathF.Floor((y - RowBox(0, list.Width, look, dpi).Y) / ((RowTitle + RowState + RowGap) * look.Scale * dpi));
        return OnPanel(list, dpi, x, y) && row >= 0 && row < list.Rows.Count ? (int)row : null;
    }

    /// Where a row lies in the list's window, with its half of the space to the next ones.
    private static WatcherBox RowBox(int row, float width, WatcherLook look, float dpi)
    {
        var s = look.Scale * dpi;
        var (inset, tall) = ((ListPadV - RowGap / 2) * s, (RowTitle + RowState + RowGap) * s);
        return new(ListMargin * dpi + inset, ListMargin * dpi + inset + row * tall, width - 2 * (ListMargin * dpi + inset), tall);
    }

    /// The list of a card's subagents: for each its task, and under it what it does, what it is and for
    /// how long. The panel is the cards', edged in the color of the marks it explains. Everything around
    /// it is unseen but takes the pointer. lit: the row a click would open.
    public static void DrawList(PixelCanvas canvas, WatcherCard card, WatcherList list, WatcherLook look, float dpi, int? lit = null)
    {
        canvas.Clear(0x01000000);
        var s = look.Scale * dpi;
        var neon = look.Style == WatcherStyle.Neon;
        var family = neon ? Mono : null;
        var edge = Color(WatcherStatus.Subagent, look.Style);
        var (x, y, width, height, radius) = (ListMargin * dpi, ListMargin * dpi, canvas.Width - 2 * ListMargin * dpi, canvas.Height - 2 * ListMargin * dpi, 10 * dpi);
        if (neon)
            for (var layer = 3; layer >= 1; layer--)
            {
                var grow = 2.5f * layer * dpi;
                canvas.FillRoundRect(x - grow, y - grow, width + 2 * grow, height + 2 * grow, radius + grow, Argb(edge, 0.05f));
            }
        canvas.FillRoundRect(x, y, width, height, radius, Argb(0x0B0B0D, 0.93f));
        if (neon) canvas.StrokeRoundRect(x + 0.75f * dpi, y + 0.75f * dpi, width - 1.5f * dpi, height - 1.5f * dpi, radius, 1.5f * dpi, Argb(edge, 0.6f));
        else canvas.StrokeRoundRect(x + 0.5f * dpi, y + 0.5f * dpi, width - dpi, height - dpi, radius, dpi, Argb(edge, 0.3f));

        if (lit is { } under)
        {
            var box = RowBox(under, canvas.Width, look, dpi);
            canvas.FillRoundRect(box.X, box.Y, box.Width, box.Height, 5 * dpi, Argb(0xFFFFFF, 0.09f));
        }

        var dim = Argb(0xFFFFFF, 0.6f);
        var right = x + width - ListPadH * s;
        var at = y + ListPadV * s;
        foreach (var row in list.Rows)
        {
            var color = Color(row.Status, look.Style);
            var left = x + ListPadH * s + RowInset(row, s, dpi);
            canvas.FillRoundRect(left - 3 * s - 8 * dpi, at + s, 3 * s, (RowTitle + RowState - 2) * s, 1.5f * dpi, Argb(color, 0.9f));

            var title = left;
            if (Dot(card, row) is { } account)
            {
                canvas.FillRoundRect(title, at + (RowTitle - 6) / 2 * s, 6 * s, 6 * s, 3 * s, Argb(account, 1));
                title += 10 * s;
            }
            canvas.Text(row.Title, title, at, right - title, RowTitle * s, TitlePx * s, TextWeight.Semibold, Argb(0xFFFFFF, 1), 0, family, trim: true);

            var line = at + RowTitle * s;
            var end = right;
            if (row.Time is { } time)
            {
                var wide = canvas.Measure(time, StatePx * s, TextWeight.Regular, family).Width + dpi;
                canvas.Text(time, right - wide, line, wide, RowState * s, StatePx * s, TextWeight.Regular, dim, 2, family);
                end -= wide + 8 * s;
            }
            var doing = canvas.Measure(row.Doing, StatePx * s, TextWeight.Semibold, family).Width;
            canvas.Text(row.Doing, left, line, MathF.Min(doing + dpi, end - left), RowState * s, StatePx * s, TextWeight.Semibold, Argb(color, 0.95f), 0, family, trim: true);
            if (row.Detail is { } detail && end - left - doing > 24 * s) canvas.Text(" · " + detail, left + doing, line, end - left - doing, RowState * s, StatePx * s, TextWeight.Regular, dim, 0, family, trim: true);
            at += (RowTitle + RowState + RowGap) * s;
        }
        if (list.More > 0) canvas.Text($"+{list.More} more", x + ListPadH * s + 3 * s + 8 * dpi, at, right - x - ListPadH * s, RowState * s, StatePx * s, TextWeight.Semibold, dim, 0, family);
    }

    /// Sample sessions for the preview in Settings and the snapshots: one of each state, two of them
    /// with subagents at work (one goes on by itself meanwhile, one waits for them).
    public static IReadOnlyList<WatcherCard> Samples(bool accounts = false)
    {
        var now = DateTimeOffset.Now;
        WatcherCard One(string id, string folder, SessionState state, string branch, string? title, double context, SessionSource source, uint? account = null, params WatchedSubagent[] subagents) =>
            new(new WatchedSession(id, @"C:\code\" + folder, state, now, now.AddMinutes(-30))
            {
                GitBranch = branch, Title = title, Source = source, Model = "claude-opus-5-5",
                ContextTokens = context > 0 ? (int)(context * 200_000) : null, ContextMax = context > 0 ? 200_000 : null,
                Subagents = subagents,
            }, accounts ? account ?? ClawdColors.Coral : null);
        WatchedSubagent Helper(string kind, SessionState state, string task, int minutes) => new(kind, state) { Task = task, Model = "claude-haiku-5-5", Since = now.AddMinutes(-minutes) };
        return
        [
            One("s-web", "web-app", SessionState.Thinking, "feature/checkout", "Rework the checkout flow", 0.42, SessionSource.Editor, null,
                Helper("Explore", SessionState.Thinking, "Find every checkout form", 4), Helper("Explore", SessionState.ToolExec, "Check how tax is rounded", 2)),
            One("s-api", "api-server", SessionState.ToolExec, "main", "Add rate limiting", 0.71, SessionSource.Terminal, ClawdColors.Others[0]),
            One("s-infra", "infra", SessionState.Waiting, "fix/dns", null, 0.18, SessionSource.Terminal),
            One("s-docs", "docs", SessionState.Idle, "main", "Write the release notes", 0.9, SessionSource.Editor, ClawdColors.Others[0]),
            One("s-data", "data-pipeline", SessionState.Subagent, "main", null, 0.55, SessionSource.Terminal, null, Helper("Explore", SessionState.Thinking, "Trace the nightly import", 1)),
            One("s-mobile", "mobile", SessionState.Compacting, "release/2.4", null, 0, SessionSource.Unknown),
        ];
    }

    /// A still picture of the strip for a preview: every card at one proximity, in a box that fits it.
    /// under: the card the pointer is on, grown to its full size.
    public static PixelCanvas Still(IReadOnlyList<WatcherCard> cards, WatcherLook look, float dpi, float proximity, int? under = null)
    {
        var (width, height) = Box(cards.Count, look, dpi);
        var poses = cards.Select((_, i) => new WatcherPose(i == under ? 1 : proximity)).ToArray();
        // As tall as the stack is in these poses, not as it could get.
        var s = look.Scale * dpi;
        var stack = poses.Sum(p => Lerp(BarHeight, CardHeight, p.Proximity)) * s + Math.Max(0, cards.Count - 1) * Spacing * dpi;
        height = (int)MathF.Ceiling(stack + 2 * PadV * dpi);
        if (proximity < 0.15f) width = (int)MathF.Ceiling((BarWidth * s + 2 * PadEdge * dpi) + 16 * dpi);
        var canvas = new PixelCanvas(width, height);
        Draw(canvas, cards, poses, look, dpi, open: proximity > 0.3f);
        // A preview has no pointer: clear the unseen zone that would take it.
        canvas.Flush();
        unsafe
        {
            for (var i = 0; i < canvas.Width * canvas.Height; i++)
                if (canvas.Pixels[i] == 0x01000000) canvas.Pixels[i] = 0;
        }
        return canvas;
    }

    public static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0, 1);

    private static uint Argb(uint rgb, float alpha) => ((uint)MathF.Round(Math.Clamp(alpha, 0, 1) * 255) << 24) | (rgb & 0xFFFFFF);
}
