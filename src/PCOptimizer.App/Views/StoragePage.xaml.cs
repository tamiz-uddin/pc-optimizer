using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PCOptimizer.App.Services;
using PCOptimizer.App.ViewModels;
using PCOptimizer.Core;
using PCOptimizer.Core.Storage;
using Windows.Storage.Pickers;

namespace PCOptimizer.App.Views;

public sealed partial class StoragePage : Page
{
    public StorageViewModel ViewModel { get; } = new();

    public StoragePage()
    {
        InitializeComponent();
        ViewModel.CurrentChanged += DrawMap;
        Unloaded += (_, _) => ViewModel.Cancel();
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ViewModel.ScanAsync();
    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel.Cancel();
    private void Map_SizeChanged(object sender, SizeChangedEventArgs e) => DrawMap();

    private void Crumbs_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Index >= 0 && args.Index < ViewModel.Breadcrumb.Count) ViewModel.Open(ViewModel.Breadcrumb[args.Index]);
    }

    private void Folder_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FolderRow row && row.Node.Children.Count > 0) ViewModel.Open(row.Node);
    }

    private static readonly Windows.UI.Color[] TreemapPalette =
    [
        Windows.UI.Color.FromArgb(225, 59, 130, 246),  // electric blue
        Windows.UI.Color.FromArgb(225, 99, 102, 241),  // indigo
        Windows.UI.Color.FromArgb(225, 139, 92, 246),  // violet
        Windows.UI.Color.FromArgb(225, 14, 165, 233),  // sky
        Windows.UI.Color.FromArgb(225, 20, 184, 166),  // teal
        Windows.UI.Color.FromArgb(225, 16, 185, 129),  // emerald
        Windows.UI.Color.FromArgb(225, 245, 158, 11),  // amber
        Windows.UI.Color.FromArgb(225, 244, 63, 94),   // rose
    ];

    /// <summary>Draws the current folder's children as a squarified treemap.</summary>
    private void DrawMap()
    {
        Map.Children.Clear();
        var node = ViewModel.Current;
        double w = Map.ActualWidth, h = Map.ActualHeight;
        if (node is null || w < 10 || h < 10) return;

        var items = node.Children.Where(c => c.Size > 0).Take(60).ToList();
        if (node.FilesSize > 0) items.Add(new FolderNode("(files)", node.FullPath, node)); // placeholder for loose files
        var weights = items.Select(i => (double)(i.Name == "(files)" ? node.FilesSize : i.Size)).ToList();

        foreach (var r in Treemap.Layout(weights, 0, 0, w, h))
        {
            var item = items[r.Index];
            bool files = item.Name == "(files)";
            var baseColor = files
                ? Windows.UI.Color.FromArgb(190, 100, 116, 139)
                : TreemapPalette[r.Index % TreemapPalette.Length];
            var rect = new Rectangle
            {
                Width = Math.Max(0, r.Width - 3),
                Height = Math.Max(0, r.Height - 3),
                Fill = new SolidColorBrush(baseColor),
                Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(48, 255, 255, 255)),
                StrokeThickness = 1,
                RadiusX = 6,
                RadiusY = 6,
            };
            Canvas.SetLeft(rect, r.X + 1.5);
            Canvas.SetTop(rect, r.Y + 1.5);
            ToolTipService.SetToolTip(rect, $"{(files ? "Files in this folder" : item.Name)}\n{ByteSize.Format((long)weights[r.Index])}");
            if (!files && item.Children.Count > 0) rect.Tapped += (_, _) => ViewModel.Open(item);
            Map.Children.Add(rect);

            if (r.Width > 72 && r.Height > 36)
            {
                var label = new TextBlock
                {
                    Text = $"{(files ? "Files" : item.Name)}\n{ByteSize.Format((long)weights[r.Index])}",
                    Foreground = new SolidColorBrush(Colors.White),
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    MaxWidth = r.Width - 14,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(label, r.X + 9);
                Canvas.SetTop(label, r.Y + 7);
                Map.Children.Add(label);
            }
        }
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (FileList.SelectedItem is FileRow row) Ui.OpenFolder(row.File.Path);
    }

    private async void RecycleFile_Click(object sender, RoutedEventArgs e)
    {
        if (FileList.SelectedItem is not FileRow row) return;
        if (!await Ui.ConfirmAsync(XamlRoot, $"Move {row.Name} to the Recycle Bin?", $"{row.SizeText}. You can restore it from the Recycle Bin.", "Move")) return;
        await Ui.MessageAsync(XamlRoot, "Storage", ViewModel.RecycleFile(row));
    }

    private async void ChooseScanFolder_Click(object sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync() is { } path)
        {
            if (!ViewModel.Locations.Contains(path)) ViewModel.Locations.Add(path);
            ViewModel.Location = path;
        }
    }

    private async void ChooseDuplicateFolder_Click(object sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync() is { } path) ViewModel.DuplicateFolder = path;
    }

    private static async Task<string?> PickFolderAsync()
    {
        if (App.Window is not { } window) return null;
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    private async void FindDuplicates_Click(object sender, RoutedEventArgs e) => await ViewModel.FindDuplicatesAsync();
    private void SelectAllButOldest_Click(object sender, RoutedEventArgs e) => ViewModel.SelectAllButOldest();

    private async void RecycleDuplicates_Click(object sender, RoutedEventArgs e)
    {
        int count = ViewModel.Duplicates.Sum(g => g.Files.Count(f => f.IsSelected));
        if (count == 0) return;
        if (!await Ui.ConfirmAsync(XamlRoot, $"Move {count} files to the Recycle Bin?", "You can restore them from the Recycle Bin.", "Move")) return;
        await Ui.MessageAsync(XamlRoot, "Duplicate files", ViewModel.RecycleSelectedDuplicates());
    }

    private async void ChooseAdvisorFolder_Click(object sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync() is { } path) ViewModel.AdvisorFolder = path;
    }

    private async void RunAdvisor_Click(object sender, RoutedEventArgs e) => await ViewModel.RunAdvisorAsync();

    private async void RecycleRecommendations_Click(object sender, RoutedEventArgs e)
    {
        int count = ViewModel.Recommendations.Count(r => r.IsSelected);
        if (count == 0) return;
        if (!await Ui.ConfirmAsync(XamlRoot, $"Move {count} item(s) to the Recycle Bin?", "You can restore them from the Recycle Bin anytime.", "Move")) return;
        await Ui.MessageAsync(XamlRoot, "Smart Advisor", ViewModel.RecycleSelectedRecommendations());
    }
}
