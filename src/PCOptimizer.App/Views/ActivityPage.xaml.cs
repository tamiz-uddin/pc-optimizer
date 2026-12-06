using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using PCOptimizer.App.Services;
using PCOptimizer.Core;
using PCOptimizer.Core.Processes;

namespace PCOptimizer.App.Views;

public sealed partial class ActivityPage : Page
{
    private List<HistoryPoint> _points = [];

    public ActivityPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Load();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Load();

    private void Load()
    {
        _points = AppServices.Monitor.History.Snapshot();
        if (_points.Count == 0)
        {
            TimeText.Text = "No history yet. Points are recorded every 10 seconds.";
            return;
        }
        // Chart at most ~600 points so drawing stays cheap.
        int step = Math.Max(1, _points.Count / 600);
        CpuChart.SetValues(_points.Where((_, i) => i % step == 0).Select(p => p.TotalCpu).ToList());
        TimeSlider.Maximum = _points.Count - 1;
        TimeSlider.Value = _points.Count - 1;
        Show(_points.Count - 1);
    }

    private void TimeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_points.Count > 0) Show((int)e.NewValue);
    }

    private void Show(int index)
    {
        var p = _points[Math.Clamp(index, 0, _points.Count - 1)];
        TimeText.Text = $"{p.Time:HH:mm:ss} ({(DateTime.Now - p.Time).TotalMinutes:0} min ago) · CPU {p.TotalCpu:0}% · memory {p.MemoryPercent:0}%";
        TopList.ItemsSource = p.Top.OrderByDescending(x => x.CpuPercent)
            .Select(x => $"{x.Name}   ·   CPU {x.CpuPercent:0.0}%   ·   {ByteSize.Format(x.WorkingSetBytes)}" + (x.GpuPercent > 0 ? $"   ·   GPU {x.GpuPercent:0}%" : ""))
            .ToList();
    }
}
