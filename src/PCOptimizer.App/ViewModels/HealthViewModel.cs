using System.Collections.ObjectModel;
using System.Net;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using PCOptimizer.App.Services;
using PCOptimizer.Core.Broker;
using PCOptimizer.Core.Health;
using Windows.UI;

namespace PCOptimizer.App.ViewModels;

public sealed class FindingRow(HealthFinding finding)
{
    public HealthFinding Finding { get; } = finding;
    public string Area => Finding.Area;
    public string Title => Finding.Title;
    public string Detail => Finding.Detail;
    public bool HasDetail => Finding.Detail.Length > 0;
    public bool HasAction => Finding.ActionText is not null;
    public string ActionText => Finding.ActionText ?? "";
    public string SeverityLabel => Finding.Severity switch
    {
        Severity.Critical => "Critical",
        Severity.Warning => "Warning",
        Severity.Info => "Info",
        _ => "Healthy",
    };
    public string Glyph => Finding.Severity switch
    {
        Severity.Good => "\uE73E",      // check
        Severity.Info => "\uE946",      // info
        Severity.Warning => "\uE7BA",   // warning
        _ => "\uEA39",                  // error
    };
    public Brush SeverityBrush { get; } = new SolidColorBrush(finding.Severity switch
    {
        Severity.Critical => Color.FromArgb(255, 232, 72, 85),
        Severity.Warning => Color.FromArgb(255, 245, 158, 11),
        Severity.Info => Color.FromArgb(255, 59, 130, 246),
        _ => Color.FromArgb(255, 34, 197, 94),
    });
    public int Order => Finding.Severity switch { Severity.Critical => 0, Severity.Warning => 1, Severity.Info => 2, _ => 3 };
}

public sealed partial class HealthViewModel : ObservableObject
{
    private List<HealthFinding> _basic = [];
    private List<HealthFinding> _security = [];
    private List<HealthFinding> _machine = [];
    private UserSecurity? _userSecurity;

    public HealthViewModel() => Summary = "Run a check to inspect storage, stability, memory, and security.";

    public ObservableCollection<FindingRow> Findings { get; } = [];

    [ObservableProperty] public partial string Summary { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial int CriticalCount { get; set; }
    [ObservableProperty] public partial int WarningCount { get; set; }
    [ObservableProperty] public partial int InfoCount { get; set; }
    [ObservableProperty] public partial int GoodCount { get; set; }

    public async Task RunBasicAsync()
    {
        IsBusy = true;
        try
        {
            _basic = await Task.Run(HealthChecker.CheckBasics);
            _userSecurity = await Task.Run(HealthChecker.ReadUserSecurity);
            _security = HealthChecker.SecurityFindings(_userSecurity, null);
            Publish();
        }
        finally { IsBusy = false; }
    }

    public async Task RunFullAsync()
    {
        IsBusy = true;
        try
        {
            var r = await AppServices.Broker.SendAsync(BrokerOperation.ReadMachineHealth);
            if (r.Ok && r.Health is { } health)
            {
                _machine = HealthChecker.MachineFindings(health);
                _userSecurity ??= await Task.Run(HealthChecker.ReadUserSecurity);
                _security = HealthChecker.SecurityFindings(_userSecurity, health.Security);
            }
            else Summary = r.Message;
            Publish();
        }
        catch (Exception e) when (e is IOException or FileNotFoundException) { Summary = e.Message; }
        finally { IsBusy = false; }
    }

    private void Publish()
    {
        Findings.Clear();
        foreach (var f in _basic.Concat(_machine).Concat(_security).Select(f => new FindingRow(f)).OrderBy(f => f.Order).ThenBy(f => f.Area))
            Findings.Add(f);

        CriticalCount = Findings.Count(f => f.Finding.Severity == Severity.Critical);
        WarningCount = Findings.Count(f => f.Finding.Severity == Severity.Warning);
        InfoCount = Findings.Count(f => f.Finding.Severity == Severity.Info);
        GoodCount = Findings.Count(f => f.Finding.Severity == Severity.Good);

        int problems = CriticalCount + WarningCount;
        Summary = problems == 0
            ? $"All clear — {GoodCount} checks passed with no critical issues."
            : $"{problems} item(s) need attention ({CriticalCount} critical, {WarningCount} warning).";
    }

    /// <summary>Plain-text report the user can save. Nothing is uploaded.</summary>
    public string BuildReport() =>
        $"PC Optimizer health report, {DateTime.Now:d MMMM yyyy HH:mm}\r\n\r\n" +
        string.Join("\r\n", Findings.Select(f => $"[{f.Finding.Severity}] {f.Area}: {f.Title}" + (f.HasDetail ? $"\r\n    {f.Detail}" : "")));

    /// <summary>Self-contained local HTML report with clean styling. Nothing is uploaded.</summary>
    public string BuildHtmlReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>PC Optimizer Health Report</title>");
        sb.AppendLine("<style>body{font-family:'Segoe UI',system-ui,sans-serif;background:#0f172a;color:#e2e8f0;max-width:900px;margin:32px auto;padding:0 20px}");
        sb.AppendLine("h1{margin-bottom:4px}.meta{color:#94a3b8;margin-bottom:24px}.card{background:#1e293b;border-radius:10px;padding:14px 18px;margin-bottom:10px;border-left:4px solid #3b82f6}");
        sb.AppendLine(".Critical{border-color:#ef4444}.Warning{border-color:#f59e0b}.Good{border-color:#22c55e}.Info{border-color:#3b82f6}");
        sb.AppendLine(".title{font-weight:600;font-size:15px}.area{font-size:12px;color:#94a3b8;margin-top:2px}.detail{font-size:13px;color:#cbd5e1;margin-top:6px}</style></head><body>");
        sb.AppendLine($"<h1>PC Optimizer Health Report</h1><div class=\"meta\">Generated {WebUtility.HtmlEncode(DateTime.Now.ToString("d MMMM yyyy, HH:mm"))} · {WebUtility.HtmlEncode(Summary)}</div>");
        foreach (var f in Findings)
        {
            sb.AppendLine($"<div class=\"card {f.Finding.Severity}\"><div class=\"title\">{WebUtility.HtmlEncode(f.Title)}</div>");
            sb.AppendLine($"<div class=\"area\">{WebUtility.HtmlEncode(f.Area)} · {WebUtility.HtmlEncode(f.SeverityLabel)}</div>");
            if (f.HasDetail) sb.AppendLine($"<div class=\"detail\">{WebUtility.HtmlEncode(f.Detail)}</div>");
            sb.AppendLine("</div>");
        }
        sb.AppendLine("</body></html>");
        return sb.ToString();
    }
}
