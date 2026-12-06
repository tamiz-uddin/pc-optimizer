using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using PCOptimizer.App.Services;

namespace PCOptimizer.App;

/// <summary>
/// Custom entry point: single instance (a second launch activates the running one, which may
/// be sitting in the tray) and a headless --maintenance mode for the scheduled task.
/// </summary>
public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        if (args.Contains("--maintenance")) return Maintenance.Run();

        var instance = AppInstance.FindOrRegisterForKey("PCOptimizer.Main");
        if (!instance.IsCurrent)
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            // Redirect off the STA thread; waiting on it here would deadlock.
            Task.Run(() => instance.RedirectActivationToAsync(activation).AsTask()).Wait();
            return 0;
        }
        instance.Activated += (_, _) => App.UiQueue?.TryEnqueue(() => ((App)Application.Current).ShowWindow());

        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }
}
