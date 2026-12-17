using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using TokenWidget.UI;

namespace TokenWidget.Controls;

/// Bars for the last hours or days, or a strip and a year of day cells, from a list of values.
/// Bars: height by value, on a track. Cells: column after column, Rows cells high; a cell's shade
/// steps with its value (none, then four steps of the usage color), and null cells (days still to
/// come) stay blank. Lays itself out again when its width changes.
public sealed partial class ActivityChart : UserControl
{
    private IReadOnlyList<double?> _values = [];

    public ActivityChart()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Draw();
    }

    /// Bars or Cells.
    public string Mode { get; set; } = "Bars";

    /// Cell rows: 1 for a strip, 7 for a year of weeks.
    public int Rows { get; set; } = 1;

    /// Space between bars or cells, in epx.
    public double Gap { get; set; } = 2;

    /// The first cell's day. Set on the year (Rows 7) to name the months above the columns, every
    /// other weekday beside the rows, and draw the Less / More legend under them.
    public DateOnly? Start { get; set; }

    /// Legend squares and the legend's own tag, so a count of day cells can leave them out.
    public const string LegendTag = "legend";

    public void Show(IEnumerable<double> values) => Show(values.Select(v => (double?)v));

    public void Show(IEnumerable<double?> values)
    {
        _values = [.. values];
        Draw();
    }

    /// The shade step a cell takes: 0 empty, then 1 to 4 by its share of the largest value.
    public static int Step(double value, double max) =>
        value <= 0 || max <= 0 ? 0 : Math.Clamp((int)Math.Ceiling(4 * value / max), 1, 4);

    /// A step's opacity over the usage color: 0.4, 0.6, 0.8, then full, so each step reads apart.
    public static double StepOpacity(int step) => step <= 0 ? 1 : 0.2 + 0.2 * Math.Min(step, 4);

    private void Draw()
    {
        Surface.Children.Clear();
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || _values.Count == 0) return;
        var max = _values.Max(v => v ?? 0);
        if (Mode == "Cells") DrawCells(width, max);
        else DrawBars(width, height, max);
    }

    private void DrawBars(double width, double height, double max)
    {
        Add(new Rectangle { Style = Look("TrackStyle"), Width = width, Height = height }, 0, 0);
        var n = _values.Count;
        var bar = (width - Gap * (n + 1)) / n;
        if (bar <= 0) return;
        var room = height - 2 * Gap;
        for (var i = 0; i < n; i++)
        {
            var value = _values[i] ?? 0;
            if (value <= 0 || max <= 0) continue;
            // At least 2 epx, so a small hour still shows.
            var h = Math.Max(2, room * value / max);
            Add(new Rectangle { Style = Look("BarStyle"), Width = bar, Height = h }, Gap + i * (bar + Gap), height - Gap - h);
        }
    }

    private void DrawCells(double width, double max)
    {
        var rows = Math.Max(1, Rows);
        var columns = (int)Math.Ceiling(_values.Count / (double)rows);
        var labelled = Start is not null && rows == 7;
        var culture = CultureInfo.CurrentCulture.DateTimeFormat;

        // The year: weekday names in a gutter on the left, month names in a band on top.
        var dayLabels = new List<(int Row, TextBlock Text)>();
        double gutter = 0, top = 0, labelHeight = 0;
        if (labelled)
        {
            foreach (var row in new[] { 1, 3, 5 })
            {
                var text = Label(culture.AbbreviatedDayNames[(int)Start!.Value.AddDays(row).DayOfWeek]);
                dayLabels.Add((row, text));
                gutter = Math.Max(gutter, text.DesiredSize.Width);
                labelHeight = text.DesiredSize.Height;
            }
            gutter = Math.Ceiling(gutter / Space.Xs) * Space.Xs + Space.Sm;
            top = labelHeight + Space.Xs;
        }

        // In a narrow window the gaps would eat the cells: close them up to 2 epx before cells go under 8.
        var gap = Gap;
        var cell = (width - gutter - gap * (columns - 1)) / columns;
        if (cell < Space.Sm && gap > 2)
        {
            gap = 2;
            cell = (width - gutter - gap * (columns - 1)) / columns;
        }
        if (cell <= 0) return;
        // A strip's cells are taller than wide; a year's are square.
        var cellHeight = rows == 1 ? Math.Max(cell, 16) : cell;
        var gridHeight = rows * cellHeight + (rows - 1) * gap;
        double X(int column) => gutter + column * (cell + gap);
        double Y(int row) => top + row * (cellHeight + gap);

        for (var i = 0; i < _values.Count; i++)
        {
            if (_values[i] is not { } value) continue;
            var step = Step(value, max);
            var rect = new Rectangle
            {
                Style = Look(step == 0 ? "EmptyCellStyle" : "CellStyle"),
                Width = cell,
                Height = cellHeight,
                Opacity = StepOpacity(step),
            };
            Add(rect, X(i / rows), Y(i % rows));
        }
        if (!labelled)
        {
            Height = gridHeight;
            return;
        }

        foreach (var (row, text) in dayLabels) Add(text, 0, Y(row) + (cellHeight - labelHeight) / 2);
        // A month's name over the first column that starts in it, unless it would run into the last name.
        var start = Start!.Value;
        double room = 0;
        for (var c = 0; c < columns; c++)
        {
            var first = start.AddDays(c * rows);
            if (c > 0 && first.Month == start.AddDays((c - 1) * rows).Month) continue;
            // The first column's month only when it has a few columns of its own, not the tail of one.
            if (c == 0 && start.AddDays(3 * rows).Month != first.Month) continue;
            if (X(c) < room) continue;
            var text = Label(culture.AbbreviatedMonthNames[first.Month - 1]);
            if (X(c) + text.DesiredSize.Width > width) continue;
            Add(text, X(c), 0);
            room = X(c) + text.DesiredSize.Width + Space.Md;
        }

        // Less, the five shades, More: under the grid, on the right.
        var swatch = Math.Clamp(cell, Space.Sm, Space.Md);
        var legendTop = top + gridHeight + Space.Md;
        var more = Label("More");
        var less = Label("Less");
        var x = width - more.DesiredSize.Width;
        Add(more, x, legendTop + (swatch - labelHeight) / 2);
        x -= Space.Sm + 5 * swatch + 4 * gap;
        for (var step = 0; step <= 4; step++)
        {
            var rect = new Rectangle
            {
                Style = Look(step == 0 ? "EmptyCellStyle" : "CellStyle"),
                Width = swatch,
                Height = swatch,
                Opacity = StepOpacity(step),
                Tag = LegendTag,
            };
            Add(rect, x + step * (swatch + gap), legendTop);
        }
        Add(less, x - Space.Sm - less.DesiredSize.Width, legendTop + (swatch - labelHeight) / 2);
        Height = Math.Ceiling(legendTop + Math.Max(swatch, labelHeight));
    }

    private TextBlock Label(string text)
    {
        var block = new TextBlock { Text = text, Style = Look("LabelStyle") };
        block.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        return block;
    }

    private Style Look(string key) => (Style)Resources[key];

    private void Add(UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);  // grid: ok, a chart places its bars and cells by value
        Canvas.SetTop(element, y);  // grid: ok, a chart places its bars and cells by value
        Surface.Children.Add(element);
    }
}
