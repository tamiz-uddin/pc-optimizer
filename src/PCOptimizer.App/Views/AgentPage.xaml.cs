using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PCOptimizer.App.ViewModels;
using Windows.System;

namespace PCOptimizer.App.Views;

public sealed partial class AgentPage : Page
{
    public AgentViewModel ViewModel { get; } = new();

    public AgentPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ViewModel.RefreshProvider();
            PromptBox.Focus(FocusState.Programmatic);
        };
        ViewModel.Messages.CollectionChanged += (_, _) =>
            DispatcherQueue.TryEnqueue(() => ChatScroll.ChangeView(null, ChatScroll.ScrollableHeight, null));
    }

    private void OpenAiSettings_Click(object sender, RoutedEventArgs e) => App.Window?.NavigateTo("settings");
    private void EnableOffline_Click(object sender, RoutedEventArgs e) => ViewModel.EnableBuiltInOffline();
    private void NewChat_Click(object sender, RoutedEventArgs e) => ViewModel.NewSession();
    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel.Cancel();

    private async void Send_Click(object sender, RoutedEventArgs e) => await ViewModel.SendAsync();

    private async void Starter_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string prompt)
            await ViewModel.SendAsync(prompt);
    }

    private async void ApproveActions_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is AgentEntryRow entry)
            await ViewModel.ExecuteApprovedAsync(entry);
    }

    private async void InlineUndo_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is AgentActionRow row)
            await ViewModel.UndoActionRowAsync(row);
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is AgentEntryRow entry)
            AgentViewModel.SetAllSelection(entry, true);
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is AgentEntryRow entry)
            AgentViewModel.SetAllSelection(entry, false);
    }

    private async void PromptBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && !ViewModel.IsBusy)
        {
            e.Handled = true;
            await ViewModel.SendAsync();
        }
    }
}
