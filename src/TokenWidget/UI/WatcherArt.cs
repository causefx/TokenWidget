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

    /// The zone that opens the cards, and the wider one that keeps them open, from the edge inward.
    public float EnterWidth => Scale * Zone switch { WatcherZone.Narrow => 40, WatcherZone.Medium => 80, WatcherZone.Wide => 130, _ => 18 };
    public float ExitWidth => Scale * Zone switch { WatcherZone.Narrow => 100, WatcherZone.Medium => 120, WatcherZone.Wide => 150, _ => 110 };
}

/// A session on the strip, with its account's color once several accounts run (a dot before its title).
internal readonly record struct WatcherCard(WatchedSession Session, uint? AccountColor = null);

/// One card in one frame. Proximity: 0 the small bar at rest, 0.75 open, 1 the card under the pointer.
/// Stretch: the bar's width while it nudges (1: at rest). Glow and Breath: 0 to 1 through their pulses.
internal readonly record struct WatcherPose(float Proximity, float Stretch = 1, float Glow = 0.5f, float Breath = 1);

internal readonly record struct WatcherBox(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public bool Has(float x, float y) => x >= X && x < Right && y >= Y && y < Bottom;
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
    public const float BarWidth = 5, BarHeight = 22, CardWidth = 185, CardHeight = 46, OpenProximity = 0.75f;
    /// The marks beside a watcher, one per subagent at work: never more than this many (the card has the count).
    public const int MaxMarks = 4;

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

    /// The strip's window in pixels for a number of watchers: as wide as an open card and as tall as
    /// the stack with every card fully open, its subagents' marks beside it, so nothing is ever cut.
    public static (int Width, int Height) Box(int count, WatcherLook look, float dpi)
    {
        var s = look.Scale * dpi;
        return ((int)MathF.Ceiling(MathF.Max(200 * dpi, (CardWidth + 7.5f) * s + (PadEdge + 4) * dpi)),
            (int)MathF.Ceiling(count * CardHeight * s + Math.Max(0, count - 1) * Spacing * dpi + 2 * (PadV + Tolerance) * dpi));
    }

    /// How many watchers fit a screen this tall.
    public static int Fits(float height, WatcherLook look, float dpi) =>
        Math.Max(1, (int)((height - 2 * (PadV + Tolerance) * dpi + Spacing * dpi) / (CardHeight * look.Scale * dpi + Spacing * dpi)));

    /// Where each watcher lies in the box: stacked around its middle, against the docked edge.
    public static WatcherBox[] Rects(IReadOnlyList<WatcherPose> poses, WatcherLook look, float dpi, int width, int height)
    {
        var s = look.Scale * dpi;
        var rects = new WatcherBox[poses.Count];
        var total = Math.Max(0, poses.Count - 1) * Spacing * dpi;
        foreach (var pose in poses) total += Lerp(BarHeight, CardHeight, pose.Proximity) * s;
        var y = (height - total) / 2;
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

    /// How open each watcher should be for a pointer at (x, y) in the box, or 0 for all of them when
    /// the pointer is outside the zone (TokenEater's dock: all open alike, the nearest a little more).
    public static float[] Proximities(int count, float x, float y, bool open, WatcherLook look, float dpi, int width, int height)
    {
        var result = new float[count];
        var s = look.Scale * dpi;
        var zone = MathF.Max(MathF.Min(width, (open ? look.ExitWidth : look.EnterWidth) * dpi), 20 * dpi);
        var fromEdge = look.LeftSide ? x : width - x;
        if (fromEdge >= zone || fromEdge < 0) return result;
        var along = MathF.Min(1, (1 - fromEdge / zone) * 3);
        var open40 = Lerp(BarHeight, CardHeight, OpenProximity) * s;
        var gap = 6 * s;
        var top = (height - (count * open40 + Math.Max(0, count - 1) * gap)) / 2;
        for (var i = 0; i < count; i++)
        {
            result[i] = OpenProximity * along;
            if (!look.Dock) continue;
            var away = MathF.Abs(top + i * (open40 + gap) + open40 / 2 - y);
            var range = 120 * dpi;
            if (away < range) result[i] = MathF.Min(1, result[i] + 0.12f * (1 + MathF.Cos(away / range * MathF.PI)) / 2 * along);
        }
        return result;
    }

    /// Whether the strip takes the pointer at (x, y): near the edge, level with the stack. Closed,
    /// that is the bars; open, the cards, over the wider zone.
    public static bool Takes(float x, float y, bool open, IReadOnlyList<WatcherBox> rects, WatcherLook look, float dpi, int width)
    {
        if (rects.Count == 0) return false;
        var fromEdge = look.LeftSide ? x : width - x;
        var zone = MathF.Min(width, (open ? look.ExitWidth : look.EnterWidth) * dpi);
        return fromEdge >= 0 && fromEdge <= zone && y >= rects[0].Y - Tolerance * dpi && y <= rects[^1].Bottom + Tolerance * dpi;
    }

    /// The strip: every watcher in its pose, over the zone that takes the pointer (alpha 1, unseen,
    /// which is what makes a layered window take clicks there and let them through everywhere else).
    public static WatcherBox[] Draw(PixelCanvas canvas, IReadOnlyList<WatcherCard> cards, IReadOnlyList<WatcherPose> poses, WatcherLook look, float dpi, bool open)
    {
        canvas.Clear(0);
        var rects = Rects(poses, look, dpi, canvas.Width, canvas.Height);
        if (cards.Count == 0) return rects;
        var zone = MathF.Min(canvas.Width, (open ? look.ExitWidth : look.EnterWidth) * dpi);
        var top = rects[0].Y - Tolerance * dpi;
        canvas.FillRoundRect(look.LeftSide ? 0 : canvas.Width - zone, top, zone, rects[^1].Bottom + Tolerance * dpi - top, 0, 0x01000000);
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
        return
        [
            One("s-web", "web-app", SessionState.Thinking, "feature/checkout", "Rework the checkout flow", 0.42, SessionSource.Editor, null, new("Explore", SessionState.Thinking), new("Explore", SessionState.ToolExec)),
            One("s-api", "api-server", SessionState.ToolExec, "main", "Add rate limiting", 0.71, SessionSource.Terminal, ClawdColors.Others[0]),
            One("s-infra", "infra", SessionState.Waiting, "fix/dns", null, 0.18, SessionSource.Terminal),
            One("s-docs", "docs", SessionState.Idle, "main", "Write the release notes", 0.9, SessionSource.Editor, ClawdColors.Others[0]),
            One("s-data", "data-pipeline", SessionState.Subagent, "main", null, 0.55, SessionSource.Terminal, null, new WatchedSubagent("Explore", SessionState.Thinking)),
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
