using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace PCOptimizer.App.Controls;

/// <summary>
/// Sleek 270-degree radial telemetry gauge drawn with native XAML Path/ArcSegment.
/// Supports automatic semantic coloring (normal -> caution -> critical) or a custom color.
/// </summary>
public sealed partial class RadialGauge : Grid
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(RadialGauge),
        new PropertyMetadata(0.0, (d, _) => ((RadialGauge)d).Redraw()));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(RadialGauge),
        new PropertyMetadata(100.0, (d, _) => ((RadialGauge)d).Redraw()));

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(RadialGauge),
        new PropertyMetadata("", (d, _) => ((RadialGauge)d).UpdateLabel()));

    private readonly Microsoft.UI.Xaml.Shapes.Path _track = new()
    {
        StrokeThickness = 7,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        IsHitTestVisible = false,
    };

    private readonly Microsoft.UI.Xaml.Shapes.Path _arc = new()
    {
        StrokeThickness = 7,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        IsHitTestVisible = false,
    };

    private readonly TextBlock _valueText = new()
    {
        FontSize = 18,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    private readonly TextBlock _labelText = new()
    {
        FontSize = 10,
        Opacity = 0.65,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    public RadialGauge()
    {
        Children.Add(_track);
        Children.Add(_arc);

        var center = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = -2,
        };
        center.Children.Add(_valueText);
        center.Children.Add(_labelText);
        Children.Add(center);

        SizeChanged += (_, _) => Redraw();
        Loaded += (_, _) =>
        {
            UpdateLabel();
            Redraw();
        };
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public Color? AccentColor { get; set; }

    public bool UseSemanticColor { get; set; } = true;

    private void UpdateLabel()
    {
        _labelText.Text = Label;
        _labelText.Visibility = string.IsNullOrEmpty(Label) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Redraw()
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 20) return;

        double max = Math.Max(Maximum, 0.001);
        double pct = Math.Clamp(Value / max, 0.0, 1.0);
        _valueText.Text = $"{Math.Round(pct * 100):0}%";

        double cx = ActualWidth / 2.0;
        double cy = ActualHeight / 2.0;
        double radius = Math.Max(4, size / 2.0 - 6);

        // 270-degree sweep starting from bottom-left (135 deg) clockwise to bottom-right (405 deg).
        const double startDeg = 135.0;
        const double sweepTotal = 270.0;

        // Crisp visible track ring in both Light and Dark themes.
        _track.Stroke = new SolidColorBrush(Color.FromArgb(46, 120, 130, 145));
        _track.Data = BuildArc(cx, cy, radius, startDeg, sweepTotal);

        if (pct < 0.005)
        {
            _arc.Visibility = Visibility.Collapsed;
            return;
        }

        _arc.Visibility = Visibility.Visible;
        _arc.Stroke = new SolidColorBrush(ResolveColor(pct));
        _arc.Data = BuildArc(cx, cy, radius, startDeg, sweepTotal * pct);
    }

    private Color ResolveColor(double pct)
    {
        if (UseSemanticColor)
        {
            if (pct >= 0.90) return Color.FromArgb(255, 232, 72, 85);   // coral red
            if (pct >= 0.75) return Color.FromArgb(255, 245, 166, 35);  // warm amber
        }
        if (AccentColor is Color c) return c;
        return Application.Current.Resources.TryGetValue("SystemAccentColor", out var res) && res is Color ac
            ? ac
            : Colors.DodgerBlue;
    }

    private static PathGeometry BuildArc(double cx, double cy, double r, double startDeg, double sweepDeg)
    {
        double clamped = Math.Min(sweepDeg, 359.9);
        double startRad = startDeg * Math.PI / 180.0;
        double endRad = (startDeg + clamped) * Math.PI / 180.0;

        var start = new Point(cx + r * Math.Cos(startRad), cy + r * Math.Sin(startRad));
        var end = new Point(cx + r * Math.Cos(endRad), cy + r * Math.Sin(endRad));

        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = end,
            Size = new Size(r, r),
            IsLargeArc = clamped > 180.0,
            SweepDirection = SweepDirection.Clockwise,
        });

        var geo = new PathGeometry();
        geo.Figures.Add(figure);
        return geo;
    }
}
