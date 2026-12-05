using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace PCOptimizer.App.Controls;

/// <summary>
/// Lightweight 0–100% area chart with subtle reference gridlines, vertical gradient fill,
/// and a live endpoint indicator dot. Drawn with native XAML shapes (AOT-safe, zero dependencies).
/// </summary>
public sealed partial class Sparkline : Grid
{
    private readonly Canvas _gridLayer = new() { IsHitTestVisible = false };
    private readonly Polygon _area = new() { IsHitTestVisible = false };
    private readonly Polyline _line = new()
    {
        StrokeThickness = 2.2,
        StrokeLineJoin = PenLineJoin.Round,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        IsHitTestVisible = false,
    };
    private readonly Canvas _dotLayer = new() { IsHitTestVisible = false };
    private readonly Ellipse _dotHalo = new() { Width = 12, Height = 12, Opacity = 0.28 };
    private readonly Ellipse _dotCore = new() { Width = 6, Height = 6 };
    private IReadOnlyList<double> _values = [];
    private Color? _resolvedColor;

    public Sparkline()
    {
        Clip = new RectangleGeometry();
        Children.Add(_gridLayer);
        Children.Add(_area);
        Children.Add(_line);
        _dotLayer.Children.Add(_dotHalo);
        _dotLayer.Children.Add(_dotCore);
        Children.Add(_dotLayer);

        SizeChanged += (_, _) =>
        {
            Clip = new RectangleGeometry { Rect = new Rect(0, 0, ActualWidth, ActualHeight) };
            RedrawGrid();
            Redraw();
        };
        Loaded += (_, _) =>
        {
            ApplyBrush();
            RedrawGrid();
            Redraw();
        };
    }

    public Brush? Stroke { get; set; }

    public Color? AccentColor { get; set; }

    /// <summary>Value drawn at the top edge (default 100).</summary>
    public double Maximum { get; set; } = 100;

    public bool ShowGridLines { get; set; } = true;

    public bool ShowLiveDot { get; set; } = true;

    public void SetValues(IReadOnlyList<double> values)
    {
        _values = values;
        Redraw();
    }

    public void ApplyBrush()
    {
        Color color;
        Brush strokeBrush;
        if (AccentColor is Color c)
        {
            color = c;
            strokeBrush = new SolidColorBrush(c);
        }
        else if (Stroke is SolidColorBrush sb)
        {
            color = sb.Color;
            strokeBrush = sb;
        }
        else if (Stroke is not null)
        {
            color = Application.Current.Resources.TryGetValue("SystemAccentColor", out var res) && res is Color ac ? ac : Colors.DodgerBlue;
            strokeBrush = Stroke;
        }
        else
        {
            color = Application.Current.Resources.TryGetValue("SystemAccentColor", out var res) && res is Color ac ? ac : Colors.DodgerBlue;
            strokeBrush = new SolidColorBrush(color);
        }

        _resolvedColor = color;
        _line.Stroke = strokeBrush;
        _dotCore.Fill = strokeBrush;
        _dotHalo.Fill = strokeBrush;

        var gradient = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
        };
        gradient.GradientStops.Add(new GradientStop { Color = Color.FromArgb(88, color.R, color.G, color.B), Offset = 0.0 });
        gradient.GradientStops.Add(new GradientStop { Color = Color.FromArgb(20, color.R, color.G, color.B), Offset = 0.7 });
        gradient.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, color.R, color.G, color.B), Offset = 1.0 });
        _area.Fill = gradient;
    }

    private void RedrawGrid()
    {
        _gridLayer.Children.Clear();
        if (!ShowGridLines || ActualWidth <= 0 || ActualHeight <= 0) return;

        var brush = Application.Current.Resources.TryGetValue("DividerStrokeColorDefaultBrush", out var b) && b is Brush db
            ? db
            : new SolidColorBrush(Color.FromArgb(30, 128, 128, 128));

        double[] ratios = [0.25, 0.5, 0.75];
        foreach (double r in ratios)
        {
            double y = ActualHeight * r;
            _gridLayer.Children.Add(new Line
            {
                X1 = 0,
                X2 = ActualWidth,
                Y1 = y,
                Y2 = y,
                Stroke = brush,
                StrokeThickness = 1,
                StrokeDashArray = [3, 4],
                Opacity = 0.6,
            });
        }
    }

    private void Redraw()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0 || _values.Count < 2)
        {
            _dotLayer.Visibility = Visibility.Collapsed;
            return;
        }

        if (_resolvedColor is null) ApplyBrush();

        const double padY = 6;
        double usableH = Math.Max(4, h - padY * 2);
        double usableW = ShowLiveDot ? Math.Max(4, w - 6) : w;
        var line = new PointCollection();
        var area = new PointCollection { new Point(0, h) };
        double step = usableW / (_values.Count - 1);
        double max = Math.Max(Maximum, 0.001);

        Point last = default;
        for (int i = 0; i < _values.Count; i++)
        {
            double ratio = Math.Clamp(_values[i], 0, max) / max;
            double y = padY + (1.0 - ratio) * usableH;
            var p = new Point(i * step, y);
            line.Add(p);
            area.Add(p);
            last = p;
        }
        area.Add(new Point(last.X, h));

        _line.Points = line;
        _area.Points = area;

        if (ShowLiveDot)
        {
            _dotLayer.Visibility = Visibility.Visible;
            Canvas.SetLeft(_dotHalo, last.X - 6);
            Canvas.SetTop(_dotHalo, last.Y - 6);
            Canvas.SetLeft(_dotCore, last.X - 3);
            Canvas.SetTop(_dotCore, last.Y - 3);
        }
        else
        {
            _dotLayer.Visibility = Visibility.Collapsed;
        }
    }
}
