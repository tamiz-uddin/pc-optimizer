using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PCOptimizer.App.Services;
using PCOptimizer.Core.Broker;
using PCOptimizer.Core.Health;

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
    public string Glyph => Finding.Severity switch
    {
        Severity.Good => "",      // check
        Severity.Info => "",      // info
        Severity.Warning => "",   // warning
        _ => "",                  // error
    };
    public int Order => Finding.Severity switch { Severity.Critical => 0, Severity.Warning => 1, Severity.Info => 2, _ => 3 };
}

public sealed partial class HealthViewModel : ObservableObject
{
    private List<HealthFinding> _basic = [];
    private List<HealthFinding> _security = [];
    private List<HealthFinding> _machine = [];
    private UserSecurity? _userSecurity;

    public HealthViewModel() => Summary = "";

    public ObservableCollection<FindingRow> Findings { get; } = [];

    [ObservableProperty] public partial string Summary { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }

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
        int problems = Findings.Count(f => f.Order <= 1);
        Summary = problems == 0
            ? "No problems found."
            : $"{problems} thing(s) need attention.";
    }

    /// <summary>Plain-text report the user can save. Nothing is uploaded.</summary>
    public string BuildReport() =>
        $"PC Optimizer health report, {DateTime.Now:d MMMM yyyy HH:mm}\r\n\r\n" +
        string.Join("\r\n", Findings.Select(f => $"[{f.Finding.Severity}] {f.Area}: {f.Title}" + (f.HasDetail ? $"\r\n    {f.Detail}" : "")));
}
