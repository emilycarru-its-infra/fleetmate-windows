using System.Runtime.InteropServices.WindowsRuntime;
using FleetMate.Core.Config;
using FleetMate.Core.Links;
using FleetMate.WinUI.Pages.Tickets;
using FleetMate.Core.Models.Tickets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;

namespace FleetMate.WinUI.Controls;

/// <summary>
/// A ticket comment's, reply's or description's formatted body, drawn
/// natively from <see cref="TdxRichBody"/>: headings, paragraphs with bold,
/// italic, underline, strikethrough and code, links, lists, quotes, code
/// blocks, tables and images. When there is no parsed body the plain
/// <see cref="FallbackText"/> shows exactly as it did before.
/// </summary>
/// <remarks>
/// The body is other people's text, so nothing here executes or loads
/// anything: there is no HTML engine, a link opens in the browser only when
/// it is http or https and only when it is clicked (its real address is its
/// tooltip), an image carried in the body as data is decoded and a remote one
/// is a link that opens the browser on request, and nothing is fetched.
/// </remarks>
public sealed class RichBodyView : UserControl
{
    public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(
        nameof(Body), typeof(TdxRichBody), typeof(RichBodyView), new PropertyMetadata(null, (d, _) => ((RichBodyView)d).Rebuild()));

    public static readonly DependencyProperty FallbackTextProperty = DependencyProperty.Register(
        nameof(FallbackText), typeof(string), typeof(RichBodyView), new PropertyMetadata("", (d, _) => ((RichBodyView)d).Rebuild()));

    public RichBodyView()
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
    }

    /// <summary>The parsed body to draw; null draws <see cref="FallbackText"/>.</summary>
    public TdxRichBody? Body
    {
        get => (TdxRichBody?)GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    /// <summary>The plain text shown when the body could not be parsed.</summary>
    public string FallbackText
    {
        get => (string)GetValue(FallbackTextProperty);
        set => SetValue(FallbackTextProperty, value);
    }

    private bool _loadExternalHere;

    /// <summary>Images from other sites wait for a click, the way Mail holds remote content: loading one tells that site the ticket was opened.</summary>
    private Button LoadExternalButton(int count)
    {
        var button = new Button
        {
            Content = count == 1 ? "Load External Image" : $"Load {count} External Images",
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(button, count == 1 ? "Load external image" : $"Load {count} external images");
        AutomationProperties.SetAutomationId(button, "TicketBodyLoadExternalImages");
        ToolTipService.SetToolTip(button, "This comment has images from outside TeamDynamix. Loading them lets those sites see that you opened it. Settings can load them automatically.");
        button.Click += (_, _) =>
        {
            _loadExternalHere = true;
            Rebuild();
        };
        return button;
    }

    private void Rebuild()
    {
        if (Body is { } body)
        {
            var images = new RichBodyBuilder.ImageContext(
                TicketBodies.WebRoot, UserPreferences.TicketsLoadExternalImages || _loadExternalHere, App.Services.Tdx != null);
            RichBodyBuilder.Images = images;
            StackPanel built;
            try { built = RichBodyBuilder.Build(body.Blocks, FontSize, 0); }
            finally { RichBodyBuilder.Images = null; }
            if (images.Held > 0) built.Children.Add(LoadExternalButton(images.Held));
            Content = built;
            return;
        }
        Content = string.IsNullOrEmpty(FallbackText)
            ? null
            : new TextBlock
            {
                IsTextSelectionEnabled = true,
                Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
                Text = FallbackText,
                TextWrapping = TextWrapping.Wrap,
            };
    }
}

/// <summary>Turns blocks into elements. Everything is built from the model and theme brushes; nothing is loaded.</summary>
internal static class RichBodyBuilder
{
    private const string CodeFont = "Cascadia Code, Consolas";
    private const int MaxInlineImageBytes = 2_000_000;

    /// <summary>What the body being built may load; set around one top-level build, on the UI thread.</summary>
    [ThreadStatic] internal static ImageContext? Images;

    /// <param name="TdxBase">The TeamDynamix address; its images load without asking.</param>
    /// <param name="AllowExternal">Images from other sites may load: the setting, or this body's button.</param>
    /// <param name="CanFetch">A TeamDynamix service is there to fetch with; in demo mode only images carried in the body draw.</param>
    internal sealed record ImageContext(Uri? TdxBase, bool AllowExternal, bool CanFetch)
    {
        /// <summary>Images held back because they are on another site.</summary>
        public int Held { get; set; }
    }

    public static StackPanel Build(IEnumerable<TdxBlock> blocks, double size, int depth)
    {
        var stack = new StackPanel { Spacing = 8 };
        RichTextBlock? flow = null;
        foreach (var block in blocks)
        {
            if (block is TdxParagraph paragraph)
            {
                if (flow is null)
                {
                    flow = NewFlow(size);
                    stack.Children.Add(flow);
                }
                flow.Blocks.Add(ParagraphOf(paragraph, size));
                continue;
            }
            flow = null;
            if (Element(block, size, depth) is { } element) stack.Children.Add(element);
        }
        foreach (var text in stack.Children.OfType<RichTextBlock>())
        {
            if (text.Blocks.LastOrDefault() is Paragraph last) last.Margin = new Thickness(0);
        }
        return stack;
    }

    private static RichTextBlock NewFlow(double size) => new()
    {
        FontSize = size,
        IsTextSelectionEnabled = true,
        TextWrapping = TextWrapping.Wrap,
    };

    private static FrameworkElement? Element(TdxBlock block, double size, int depth) => block switch
    {
        TdxHeading heading => Heading(heading, size),
        TdxCodeBlock code => Code(code.Code, size),
        TdxList list => ListOf(list, size, depth),
        TdxQuote quote => Quote(quote, size, depth),
        TdxTable table => TableOf(table, size),
        TdxRule => Rule(),
        TdxImageBlock image => ImageOf(image.Image, size),
        _ => null,
    };

    private static Paragraph ParagraphOf(TdxParagraph paragraph, double size)
    {
        var result = new Paragraph { Margin = new Thickness(0, 0, 0, 6) };
        if (paragraph.Runs.Count == 0)
        {
            // A blank paragraph is a little space, as it is when written.
            result.FontSize = 6;
            result.Inlines.Add(new Run { Text = "" });
            return result;
        }
        AddRuns(result.Inlines, paragraph.Runs, size, bold: false);
        return result;
    }

    private static RichTextBlock Heading(TdxHeading heading, double size)
    {
        var factor = heading.Level switch { 1 => 1.45, 2 => 1.28, 3 => 1.12, _ => 1.0 };
        var text = NewFlow(size * factor);
        text.Margin = new Thickness(0, heading.Level <= 3 ? 4 : 0, 0, 0);
        var paragraph = new Paragraph { FontWeight = FontWeights.SemiBold };
        AddRuns(paragraph.Inlines, heading.Runs, size * factor, bold: true);
        text.Blocks.Add(paragraph);
        AutomationProperties.SetHeadingLevel(text, heading.Level switch
        {
            1 => AutomationHeadingLevel.Level1,
            2 => AutomationHeadingLevel.Level2,
            3 => AutomationHeadingLevel.Level3,
            4 => AutomationHeadingLevel.Level4,
            5 => AutomationHeadingLevel.Level5,
            _ => AutomationHeadingLevel.Level6,
        });
        return text;
    }

    private static void AddRuns(InlineCollection target, IEnumerable<TdxRun> runs, double size, bool bold)
    {
        foreach (var run in runs)
        {
            var lines = run.Text.Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                if (index > 0) target.Add(new LineBreak());
                if (lines[index].Length > 0) target.Add(Piece(lines[index], run, size, bold));
            }
        }
    }

    private static Inline Piece(string text, TdxRun run, double size, bool bold)
    {
        var piece = new Run { Text = text };
        if (run.Style.HasFlag(TdxStyle.Bold) && !bold) piece.FontWeight = FontWeights.Bold;
        if (run.Style.HasFlag(TdxStyle.Italic)) piece.FontStyle = Windows.UI.Text.FontStyle.Italic;
        var decorations = Windows.UI.Text.TextDecorations.None;
        if (run.Style.HasFlag(TdxStyle.Underline)) decorations |= Windows.UI.Text.TextDecorations.Underline;
        if (run.Style.HasFlag(TdxStyle.Strikethrough)) decorations |= Windows.UI.Text.TextDecorations.Strikethrough;
        if (decorations != Windows.UI.Text.TextDecorations.None) piece.TextDecorations = decorations;
        if (run.Style.HasFlag(TdxStyle.Code))
        {
            piece.FontFamily = new FontFamily(CodeFont);
            piece.FontSize = Math.Round(size * 0.92);
        }
        // Only http and https are links that open; anything else is just its text.
        if (run.Link is not { IsAbsoluteUri: true } uri || uri.Scheme is not ("http" or "https")) return piece;
        var link = new Hyperlink();
        link.Inlines.Add(piece);
        ToolTipService.SetToolTip(link, uri.AbsoluteUri);
        link.Click += (_, _) => ExternalBrowser.Open(uri.AbsoluteUri);
        return link;
    }

    // Lists

    private static FrameworkElement ListOf(TdxList list, double size, int depth)
    {
        var stack = new StackPanel { Spacing = 2 };
        var bullets = new[] { "•", "◦", "▪" };
        for (var index = 0; index < list.Items.Count; index++)
        {
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(list.Ordered ? 28 : 18) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var marker = new TextBlock
            {
                Text = list.Ordered ? $"{list.Start + index}." : bullets[Math.Min(depth, bullets.Length - 1)],
                FontSize = size,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            AutomationProperties.SetAccessibilityView(marker, AccessibilityView.Raw);
            row.Children.Add(marker);
            var body = Build(list.Items[index], size, depth + 1);
            body.Spacing = 2;
            Grid.SetColumn(body, 1);
            row.Children.Add(body);
            stack.Children.Add(row);
        }
        stack.Margin = new Thickness(depth == 0 ? 4 : 0, 0, 0, 0);
        AutomationProperties.SetName(stack, list.Ordered ? $"Numbered list, {list.Items.Count} items" : $"List, {list.Items.Count} items");
        return stack;
    }

    // Quotes, code and rules

    private static Border Quote(TdxQuote quote, double size, int depth) => new()
    {
        BorderThickness = new Thickness(3, 0, 0, 0),
        BorderBrush = Brush("ControlStrongStrokeColorDefaultBrush"),
        Padding = new Thickness(10, 2, 0, 2),
        Child = Build(quote.Blocks, size, depth),
    };

    private static Border Code(string code, double size)
    {
        var border = new Border
        {
            Background = Brush("SubtleFillColorSecondaryBrush"),
            BorderBrush = Brush("ControlStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 8, 10, 8),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollMode = ScrollMode.Disabled,
                Content = new TextBlock
                {
                    Text = code,
                    FontFamily = new FontFamily(CodeFont),
                    FontSize = Math.Round(size * 0.92),
                    IsTextSelectionEnabled = true,
                },
            },
        };
        AutomationProperties.SetName(border, "Code block");
        return border;
    }

    private static Border Rule() => new()
    {
        Height = 1,
        Margin = new Thickness(0, 4, 0, 4),
        Background = Brush("ControlStrongStrokeColorDefaultBrush"),
    };

    // Tables

    private static FrameworkElement TableOf(TdxTable table, double size)
    {
        var columns = Math.Max(table.ColumnCount, 1);
        var weights = new double[columns];
        foreach (var row in table.Rows)
        {
            var column = 0;
            foreach (var cell in row.Cells)
            {
                if (cell.ColumnSpan == 1 && column < columns) weights[column] = Math.Max(weights[column], cell.Text.Length);
                column += Math.Max(cell.ColumnSpan, 1);
            }
        }

        var grid = new Grid();
        for (var c = 0; c < columns; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(Math.Clamp(weights[c], 6, 40), GridUnitType.Star),
                MinWidth = 56,
            });
        }
        var headerRows = table.HeaderRowCount;
        for (var r = 0; r < table.Rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var column = 0;
            foreach (var cell in table.Rows[r].Cells)
            {
                var span = Math.Clamp(cell.ColumnSpan, 1, Math.Max(columns - column, 1));
                var isHeader = cell.IsHeader || r < headerRows;
                var text = NewFlow(size);
                text.TextAlignment = cell.Alignment switch
                {
                    TdxAlignment.Center => TextAlignment.Center,
                    TdxAlignment.Trailing => TextAlignment.Right,
                    _ => TextAlignment.Left,
                };
                var paragraph = new Paragraph();
                if (isHeader) paragraph.FontWeight = FontWeights.SemiBold;
                AddRuns(paragraph.Inlines, cell.Runs, size, bold: isHeader);
                text.Blocks.Add(paragraph);
                var box = new Border
                {
                    Padding = new Thickness(10, 6, 10, 6),
                    BorderThickness = new Thickness(0, 0, column + span < columns ? 1 : 0, r < table.Rows.Count - 1 ? 1 : 0),
                    BorderBrush = Brush("ControlStrokeColorDefaultBrush"),
                    Background = isHeader ? Brush("SubtleFillColorSecondaryBrush") : null,
                    Child = text,
                };
                AutomationProperties.SetName(box, cell.Text);
                Grid.SetRow(box, r);
                Grid.SetColumn(box, Math.Min(column, columns - 1));
                Grid.SetColumnSpan(box, span);
                grid.Children.Add(box);
                column += span;
            }
        }

        var framed = new Border
        {
            BorderBrush = Brush("ControlStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = grid,
        };
        AutomationProperties.SetName(framed, $"Table, {table.Rows.Count} rows, {table.ColumnCount} columns");
        var copy = new MenuFlyoutItem { Text = "Copy Table" };
        copy.Click += (_, _) =>
        {
            var package = new DataPackage();
            package.SetText(table.TabSeparated);
            Clipboard.SetContent(package);
        };
        framed.ContextFlyout = new MenuFlyout { Items = { copy } };

        if (table.Caption.Count == 0) return framed;
        var caption = NewFlow(size - 1);
        var captionParagraph = new Paragraph { Foreground = Brush("TextFillColorSecondaryBrush") };
        AddRuns(captionParagraph.Inlines, table.Caption, size - 1, bold: false);
        caption.Blocks.Add(captionParagraph);
        return new StackPanel { Spacing = 4, Children = { caption, framed } };
    }

    // Images

    private static FrameworkElement? ImageOf(TdxBodyImage image, double size)
    {
        var alt = string.IsNullOrWhiteSpace(image.Alt) ? "Image" : image.Alt.Trim();
        var context = Images;
        if (context != null)
        {
            var sources = image.LoadableSources(context.TdxBase, context.AllowExternal)
                .Where(s => s.RemoteUri != null ? context.CanFetch : IsDrawableInline(s))
                .ToList();
            if (sources.Count > 0) return new BodyImageView(image, sources, size);
            if (!context.AllowExternal && image.HasExternalSource(context.TdxBase)) context.Held++;
        }
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = size };
        if (image.RemoteUri is { IsAbsoluteUri: true } uri && uri.Scheme is "http" or "https")
        {
            text.Inlines.Add(new Run { Text = $"[image: {alt}] " });
            var link = new Hyperlink();
            link.Inlines.Add(new Run { Text = "Open in browser" });
            ToolTipService.SetToolTip(link, uri.AbsoluteUri);
            link.Click += (_, _) => ExternalBrowser.Open(uri.AbsoluteUri);
            text.Inlines.Add(link);
        }
        else
        {
            text.Text = $"[image: {alt}]";
        }
        return text;
    }

    /// <summary>An image carried in the body: an image type that is not SVG, within the inline cap.</summary>
    private static bool IsDrawableInline(TdxImageSource source) =>
        source.InlineData.Count is > 0 and <= MaxInlineImageBytes
        && source.MimeType is { } mime && mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
        && !mime.Contains("svg", StringComparison.OrdinalIgnoreCase);

    private static Brush Brush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
}
