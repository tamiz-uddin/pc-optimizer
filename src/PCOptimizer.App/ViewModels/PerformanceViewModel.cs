using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PCOptimizer.App.Services;
using PCOptimizer.Core.Performance;
using PCOptimizer.Core.Settings;

namespace PCOptimizer.App.ViewModels;

public sealed partial class ProfileRow : ObservableObject
{
    public ProfileRow(PerformanceProfile profile, IReadOnlyList<PowerPlan> plans)
    {
        Id = profile.Id;
        Name = profile.Name;
        Plans = plans;
        SelectedPlan = plans.FirstOrDefault(p => p.Id == profile.PowerScheme) ?? plans.FirstOrDefault();
        ThrottleApps = string.Join(", ", profile.ThrottleApps);
        TriggerApps = string.Join(", ", profile.TriggerApps);
        Status = "";
        ActionLabel = "Activate";
        Glyph = profile.Id switch
        {
            "game" => "\uE7FC",     // gamepad
            "focus" => "\uE708",    // quiet hours / moon
            "battery" => "\uEBB8",  // battery saver
            _ => "\uEC4A",
        };
        Subtitle = profile.Id switch
        {
            "game" => "Maximize responsiveness and throttle background apps during gaming.",
            "focus" => "Balanced power with background distractions throttled.",
            "battery" => "Extend battery runtime with Power Saver and aggressive throttling.",
            _ => "Custom power and efficiency preset.",
        };
    }

    public string Id { get; }
    public string Name { get; }
    public string Glyph { get; }
    public string Subtitle { get; }
    public IReadOnlyList<PowerPlan> Plans { get; }
    [ObservableProperty] public partial PowerPlan? SelectedPlan { get; set; }
    [ObservableProperty] public partial string ThrottleApps { get; set; }
    [ObservableProperty] public partial string TriggerApps { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; }
    [ObservableProperty] public partial string ActionLabel { get; set; }
    [ObservableProperty] public partial string Status { get; set; }

    partial void OnIsActiveChanged(bool value) => ActionLabel = value ? "Deactivate" : "Activate";

    public PerformanceProfile ToProfile() => new(Id, Name, SelectedPlan?.Id, Split(ThrottleApps), Split(TriggerApps));

    private static List<string> Split(string text) =>
        text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s : s + ".exe")
            .Where(s => s.Length > 4 && s.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

public sealed partial class PerformanceViewModel : ObservableObject
{
    public PerformanceViewModel()
    {
        var plans = PowerPlanManager.List();
        foreach (var p in plans) Plans.Add(p);
        ActivePlan = plans.FirstOrDefault(p => p.Active);
        foreach (var profile in AppServices.Settings.Profiles) Profiles.Add(new ProfileRow(profile, plans));
        AutoSwitch = AppServices.Settings.AutoSwitchProfiles;
        AutoEfficiency = AppServices.Settings.AutoEfficiencyMode;
        Status = "";
        RefreshActive();
    }

    public ObservableCollection<PowerPlan> Plans { get; } = [];
    public ObservableCollection<ProfileRow> Profiles { get; } = [];

    [ObservableProperty] public partial PowerPlan? ActivePlan { get; set; }
    [ObservableProperty] public partial bool AutoSwitch { get; set; }
    [ObservableProperty] public partial bool AutoEfficiency { get; set; }
    [ObservableProperty] public partial string Status { get; set; }

    partial void OnActivePlanChanged(PowerPlan? value)
    {
        if (value is null || value.Active) return;
        Status = PowerPlanManager.SetActive(value.Id) ? $"Power plan switched to {value.Name}." : "Windows did not allow changing the power plan.";
    }

    partial void OnAutoSwitchChanged(bool value) => Save();
    partial void OnAutoEfficiencyChanged(bool value) => Save();

    public void Save()
    {
        AppServices.SaveSettings(AppServices.Settings with
        {
            Profiles = Profiles.Select(p => p.ToProfile()).ToList(),
            AutoSwitchProfiles = AutoSwitch,
            AutoEfficiencyMode = AutoEfficiency,
        });
    }

    public void Toggle(ProfileRow row)
    {
        Save();
        row.Status = row.IsActive ? AppServices.Profiles.Deactivate() : AppServices.Profiles.Activate(row.ToProfile());
        RefreshActive();
    }

    public void RefreshActive()
    {
        foreach (var p in Profiles) p.IsActive = p.Id == AppServices.Profiles.ActiveId;
    }
}
