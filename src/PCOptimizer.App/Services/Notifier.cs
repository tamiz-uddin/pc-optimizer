using Microsoft.UI.Xaml;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using PCOptimizer.Core.Diagnostics;

namespace PCOptimizer.App.Services;

/// <summary>Windows toast notifications through the Windows App SDK (works unpackaged).</summary>
public static class Notifier
{
    private static bool _ready;

    public static void Initialise()
    {
        try
        {
            AppNotificationManager.Default.NotificationInvoked += (_, _) =>
                App.UiQueue?.TryEnqueue(() => (Application.Current as App)?.ShowWindow());
            AppNotificationManager.Default.Register();
            _ready = true;
        }
        catch (Exception e)
        {
            Log.Error("Notifications unavailable", e);
        }
    }

    public static void Show(string title, string body)
    {
        if (!_ready) return;
        try
        {
            var notification = new AppNotificationBuilder().AddText(title).AddText(body).BuildNotification();
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception e)
        {
            Log.Error("Could not show a notification", e);
        }
    }
}
