using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace PCOptimizer.App.Controls;

/// <summary>
/// Minimal 0â€“100 % area chart drawn with two shapes. Cheaper than a charting
/// library and redrawn only when new values arrive or the size changes.
/// </summary>
public sealed partial class Sparkline : Grid
{
    private readonly Polyline _line = new() { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
    private readonly Polygon _area = new() { Opacity = 0.18 };
    private IReadOnlyList<double> _values = [];

    public Sparkline()
    {
        Children.Add(_area);
        Children.Add(_line);
        SizeChanged += (_, _) => Redraw();
        Loaded += (_, _) => ApplyBrush();
    }

    public Brush? Stroke { get; set; }

    /// <summary>Value drawn at the top edge (default 100).</summary>
    public double Maximum { get; set; } = 100;

    public void SetValues(IReadOnlyList<double> values)
    {
        _values = values;
        Redraw();
    }

    private void ApplyBrush()
    {
        var brush = Stroke ?? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        _line.Stroke = brush;
        _area.Fill = brush;
    }

    private void Redraw()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0 || _values.Count < 2) return;

        var line = new PointCollection();
        var area = new PointCollection { new Point(0, h) };
        double step = w / (_values.Count - 1);
        for (int i = 0; i < _values.Count; i++)
        {
            double y = h - Math.Clamp(_values[i], 0, Maximum) / Math.Max(Maximum, 0.001) * (h - 2) - 1;
            var p = new Point(i * step, y);
            line.Add(p);
            area.Add(p);
        }
        area.Add(new Point(w, h));

        _line.Points = line;
        _area.Points = area;
    }
}
