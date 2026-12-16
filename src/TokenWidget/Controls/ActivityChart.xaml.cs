using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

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

    public void Show(IEnumerable<double> values) => Show(values.Select(v => (double?)v));

    public void Show(IEnumerable<double?> values)
    {
        _values = [.. values];
        Draw();
    }

    /// The shade step a cell takes: 0 empty, then 1 to 4 by its share of the largest value.
    public static int Step(double value, double max) =>
        value <= 0 || max <= 0 ? 0 : Math.Clamp((int)Math.Ceiling(4 * value / max), 1, 4);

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
        var cell = (width - Gap * (columns - 1)) / columns;
        if (cell <= 0) return;
        // A strip's cells are taller than wide; a year's are square.
        var cellHeight = rows == 1 ? Math.Max(cell, 16) : cell;
        Height = rows * cellHeight + (rows - 1) * Gap;
        for (var i = 0; i < _values.Count; i++)
        {
            if (_values[i] is not { } value) continue;
            var step = Step(value, max);
            var rect = new Rectangle
            {
                Style = Look(step == 0 ? "EmptyCellStyle" : "CellStyle"),
                Width = cell,
                Height = cellHeight,
                Opacity = step == 0 ? 1 : 0.25 + 0.25 * step,
            };
            Add(rect, i / rows * (cell + Gap), i % rows * (cellHeight + Gap));
        }
    }

    private Style Look(string key) => (Style)Resources[key];

    private void Add(UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);  // grid: ok, a chart places its bars and cells by value
        Canvas.SetTop(element, y);  // grid: ok, a chart places its bars and cells by value
        Surface.Children.Add(element);
    }
}
