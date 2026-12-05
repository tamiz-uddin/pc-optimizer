using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using PCOptimizer.App.Services;
using PCOptimizer.Core;
using PCOptimizer.Core.Intelligence;
using PCOptimizer.Core.Processes;
using Windows.UI;

namespace PCOptimizer.App.Views;

public sealed record ActivityProcessRow(string Name, string CpuText, string MemoryText, string GpuText, bool HasGpu);
public sealed record SpikePillRow(int PointIndex, string Title, string Detail);

public sealed partial class ActivityPage : Page
{
    private List<HistoryPoint> _points = [];

    public ActivityPage()
    {
        InitializeComponent();
        CpuChart.AccentColor = Color.FromArgb(255, 59, 130, 246);
        Loaded += (_, _) => Load();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Load();

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        AppServices.Monitor.History.Clear();
        try { if (File.Exists(AppPaths.ActivityHistory)) File.Delete(AppPaths.ActivityHistory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Load();
    }

    private void Load()
    {
        _points = AppServices.Monitor.History.Snapshot();
        if (_points.Count == 0)
        {
            TimeText.Text = "Waiting for first sample (recorded every ~10 s)…";
            CpuPill.Visibility = Visibility.Collapsed;
            MemPill.Visibility = Visibility.Collapsed;
            SpikesCard.Visibility = Visibility.Collapsed;
            TopList.ItemsSource = Array.Empty<ActivityProcessRow>();
            return;
        }
        // Chart at most ~600 points so drawing stays cheap.
        int step = Math.Max(1, _points.Count / 600);
        CpuChart.SetValues(_points.Where((_, i) => i % step == 0).Select(p => p.TotalCpu).ToList());
        TimeSlider.Maximum = Math.Max(0, _points.Count - 1);
        TimeSlider.Value = _points.Count - 1;
        Show(_points.Count - 1);

        var spikes = SpikeAnalyzer.FindSpikes(_points);
        if (spikes.Count > 0)
        {
            SpikesList.ItemsSource = spikes
                .Select(s => new SpikePillRow(s.PointIndex, $"{s.Time:HH:mm:ss} · {s.PeakCpu:0}% CPU", $"{s.TopProcess} ({s.TopProcessCpu:0.0}%)"))
                .ToList();
            SpikesCard.Visibility = Visibility.Visible;
        }
        else
        {
            SpikesCard.Visibility = Visibility.Collapsed;
        }
    }

    private void JumpToSpike_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is int index && _points.Count > 0)
        {
            int clamped = Math.Clamp(index, 0, _points.Count - 1);
            TimeSlider.Value = clamped;
            Show(clamped);
        }
    }

    private void TimeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_points.Count > 0) Show((int)e.NewValue);
    }

    private void Show(int index)
    {
        var p = _points[Math.Clamp(index, 0, _points.Count - 1)];
        TimeText.Text = $"{p.Time:HH:mm:ss} ({(DateTime.Now - p.Time).TotalMinutes:0}m ago)";
        CpuPillText.Text = $"CPU {p.TotalCpu:0}%";
        MemPillText.Text = $"RAM {p.MemoryPercent:0}%";
        CpuPill.Visibility = Visibility.Visible;
        MemPill.Visibility = Visibility.Visible;

        TopList.ItemsSource = p.Top.OrderByDescending(x => x.CpuPercent)
            .Select(x => new ActivityProcessRow(
                x.Name,
                $"CPU {x.CpuPercent:0.0}%",
                ByteSize.Format(x.WorkingSetBytes),
                $"GPU {x.GpuPercent:0}%",
                x.GpuPercent > 0))
            .ToList();
    }
}
