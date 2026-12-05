using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PCOptimizer.Core.AI;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace PCOptimizer.App.Controls;

/// <summary>
/// Dynamic, theme-reactive, Native AOT-safe WinUI 3 Markdown renderer.
/// Uses MarkdownParser AST to render headings, standalone bold headers, numbered &amp; nested
/// bullet lists, blockquotes, tables, fenced code blocks (with Copy button), horizontal rules,
/// clickable links, bold, italic, strikethrough, and inline code.
/// </summary>
public sealed partial class MarkdownBlock : StackPanel
{
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(
        nameof(Markdown), typeof(string), typeof(MarkdownBlock),
        new PropertyMetadata("", (d, _) => ((MarkdownBlock)d).Render()));

    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    public MarkdownBlock()
    {
        Spacing = 8;
        Loaded += (_, _) => Render();
        ActualThemeChanged += (_, _) => Render();
    }

    public string Markdown
    {
        get => (string)GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    private void Render()
    {
        Children.Clear();
        var blocks = MarkdownParser.Parse(Markdown);
        if (blocks.Count == 0) return;

        var primaryBrush = LookupBrush("TextFillColorPrimaryBrush", Color.FromArgb(255, 24, 24, 27));
        var secondaryBrush = LookupBrush("TextFillColorSecondaryBrush", Color.FromArgb(255, 82, 82, 91));
        var tertiaryBrush = LookupBrush("TextFillColorTertiaryBrush", Color.FromArgb(255, 113, 113, 122));
        var accentBrush = LookupBrush("AccentTextFillColorPrimaryBrush", Color.FromArgb(255, 59, 130, 246));
        var surfaceBrush = LookupBrush("CardBackgroundFillColorSecondaryBrush", Color.FromArgb(24, 128, 128, 128));
        var borderBrush = LookupBrush("CardStrokeColorDefaultBrush", Color.FromArgb(40, 128, 128, 128));

        foreach (var block in blocks)
        {
            switch (block.Kind)
            {
                case MdBlockKind.Heading:
                {
                    double size = block.Level switch { 1 => 16.5, 2 => 15.5, _ => 14.2 };
                    var tb = CreateRichText(block.Inlines ?? [], primaryBrush, primaryBrush, accentBrush, size, FontWeights.SemiBold);
                    tb.Margin = new Thickness(0, Children.Count > 0 ? 6 : 0, 0, 0);
                    Children.Add(tb);
                    break;
                }

                case MdBlockKind.NumberedItem:
                {
                    var grid = new Grid { ColumnSpacing = 10, Margin = new Thickness(block.Level * 18, 0, 0, 0) };
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var badge = new Border
                    {
                        Width = 22,
                        Height = 22,
                        CornerRadius = new CornerRadius(11),
                        Background = surfaceBrush,
                        BorderBrush = borderBrush,
                        BorderThickness = new Thickness(1),
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, 1, 0, 0),
                        Child = new TextBlock
                        {
                            Text = block.Marker ?? "•",
                            FontSize = 11,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = accentBrush,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    };

                    var body = CreateRichText(block.Inlines ?? [], primaryBrush, secondaryBrush, accentBrush);
                    Grid.SetColumn(body, 1);
                    grid.Children.Add(badge);
                    grid.Children.Add(body);
                    Children.Add(grid);
                    break;
                }

                case MdBlockKind.BulletItem:
                {
                    var grid = new Grid { ColumnSpacing = 10, Margin = new Thickness(block.Level * 18, 0, 0, 0) };
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var dot = new Ellipse
                    {
                        Width = block.Level > 0 ? 5 : 6,
                        Height = block.Level > 0 ? 5 : 6,
                        Fill = block.Level > 0 ? tertiaryBrush : accentBrush,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(6, 8, 0, 0),
                        Opacity = 0.85,
                    };

                    var body = CreateRichText(block.Inlines ?? [], primaryBrush, secondaryBrush, accentBrush);
                    Grid.SetColumn(body, 1);
                    grid.Children.Add(dot);
                    grid.Children.Add(body);
                    Children.Add(grid);
                    break;
                }

                case MdBlockKind.Blockquote:
                {
                    var card = new Border
                    {
                        Background = surfaceBrush,
                        BorderBrush = accentBrush,
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        CornerRadius = new CornerRadius(0, 8, 8, 0),
                        Padding = new Thickness(12, 8, 12, 8),
                        Child = CreateRichText(block.Inlines ?? [], primaryBrush, secondaryBrush, accentBrush),
                    };
                    Children.Add(card);
                    break;
                }

                case MdBlockKind.HorizontalRule:
                {
                    Children.Add(new Border
                    {
                        Height = 1,
                        Background = borderBrush,
                        Margin = new Thickness(0, 4, 0, 4),
                    });
                    break;
                }

                case MdBlockKind.CodeBlock:
                {
                    var header = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                    header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    string lang = string.IsNullOrWhiteSpace(block.Marker) ? "CODE" : block.Marker.ToUpperInvariant();
                    header.Children.Add(new TextBlock
                    {
                        Text = lang,
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = tertiaryBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                    });

                    var copyBtn = new Button
                    {
                        Content = "Copy",
                        FontSize = 11,
                        Padding = new Thickness(8, 2, 8, 2),
                    };
                    string codeText = block.RawText;
                    copyBtn.Click += (_, _) =>
                    {
                        var pkg = new DataPackage();
                        pkg.SetText(codeText);
                        Clipboard.SetContent(pkg);
                        copyBtn.Content = "Copied";
                    };
                    Grid.SetColumn(copyBtn, 1);
                    header.Children.Add(copyBtn);

                    var stack = new StackPanel();
                    stack.Children.Add(header);
                    stack.Children.Add(new TextBlock
                    {
                        Text = codeText,
                        FontFamily = MonoFont,
                        FontSize = 12,
                        Foreground = primaryBrush,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                    });

                    Children.Add(new Border
                    {
                        Background = surfaceBrush,
                        BorderBrush = borderBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(12, 8, 12, 10),
                        Child = stack,
                    });
                    break;
                }

                case MdBlockKind.Table when block.TableRows is { Count: > 0 } rows:
                {
                    int cols = rows.Max(r => r.Count);
                    var table = new Grid();
                    for (int c = 0; c < cols; c++)
                        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    for (int r = 0; r < rows.Count; r++)
                        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                    for (int r = 0; r < rows.Count; r++)
                    {
                        bool isHeader = r == 0;
                        for (int c = 0; c < cols; c++)
                        {
                            string cell = c < rows[r].Count ? rows[r][c] : "";
                            var cellBorder = new Border
                            {
                                Background = isHeader ? surfaceBrush : null,
                                BorderBrush = borderBrush,
                                BorderThickness = new Thickness(0, 0, 0, r < rows.Count - 1 ? 1 : 0),
                                Padding = new Thickness(10, 6, 10, 6),
                                Child = CreateRichText(
                                    MarkdownParser.ParseInlines(cell),
                                    primaryBrush,
                                    isHeader ? primaryBrush : secondaryBrush,
                                    accentBrush,
                                    fontSize: 12.5,
                                    baseWeight: isHeader ? FontWeights.SemiBold : null),
                            };
                            Grid.SetRow(cellBorder, r);
                            Grid.SetColumn(cellBorder, c);
                            table.Children.Add(cellBorder);
                        }
                    }

                    Children.Add(new Border
                    {
                        BorderBrush = borderBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Child = table,
                    });
                    break;
                }

                default:
                {
                    Children.Add(CreateRichText(block.Inlines ?? [], primaryBrush, secondaryBrush, accentBrush));
                    break;
                }
            }
        }
    }

    private static RichTextBlock CreateRichText(
        IReadOnlyList<MdInline> items,
        Brush primaryBrush,
        Brush bodyBrush,
        Brush accentBrush,
        double fontSize = 13.5,
        Windows.UI.Text.FontWeight? baseWeight = null)
    {
        var rtb = new RichTextBlock
        {
            FontSize = fontSize,
            LineHeight = 21.5,
            Foreground = bodyBrush,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        };
        if (baseWeight is { } w) rtb.FontWeight = w;

        var paragraph = new Paragraph();
        foreach (var item in items)
        {
            switch (item.Kind)
            {
                case MdInlineKind.BoldItalic:
                    paragraph.Inlines.Add(new Run
                    {
                        Text = item.Text,
                        FontWeight = FontWeights.SemiBold,
                        FontStyle = Windows.UI.Text.FontStyle.Italic,
                        Foreground = primaryBrush,
                    });
                    break;

                case MdInlineKind.Bold:
                    paragraph.Inlines.Add(new Run
                    {
                        Text = item.Text,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = primaryBrush,
                    });
                    break;

                case MdInlineKind.Italic:
                    paragraph.Inlines.Add(new Run
                    {
                        Text = item.Text,
                        FontStyle = Windows.UI.Text.FontStyle.Italic,
                    });
                    break;

                case MdInlineKind.Code:
                    paragraph.Inlines.Add(new Run
                    {
                        Text = item.Text,
                        FontFamily = MonoFont,
                        FontSize = 12.5,
                        Foreground = accentBrush,
                    });
                    break;

                case MdInlineKind.Strikethrough:
                    paragraph.Inlines.Add(new Run
                    {
                        Text = item.Text,
                        TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough,
                    });
                    break;

                case MdInlineKind.Link when Uri.TryCreate(item.Url, UriKind.Absolute, out var uri):
                {
                    var link = new Hyperlink { NavigateUri = uri };
                    link.Inlines.Add(new Run { Text = item.Text, Foreground = accentBrush });
                    paragraph.Inlines.Add(link);
                    break;
                }

                default:
                    paragraph.Inlines.Add(new Run { Text = item.Text });
                    break;
            }
        }

        rtb.Blocks.Add(paragraph);
        return rtb;
    }

    private static Brush LookupBrush(string resourceKey, Color fallback) =>
        Application.Current.Resources.TryGetValue(resourceKey, out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(fallback);
}
