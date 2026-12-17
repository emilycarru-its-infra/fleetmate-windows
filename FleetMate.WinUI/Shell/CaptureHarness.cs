using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Serilog;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace FleetMate.WinUI.Shell;

/// <summary>
/// The per-panel UI QA run: <c>--capture &lt;dir&gt;</c> walks every tab and
/// Settings at a narrow and a wide window, renders the XAML root at 100% and
/// 150% to PNG, checks each panel for clipped text and unnamed controls,
/// writes <c>qa-&lt;theme&gt;.md</c>, and exits. It captures the app's theme,
/// so pair it with <c>--theme light</c> and <c>--theme dark</c>, one run each
/// (scripts/winui-qa.ps1 does both editions in both themes): switching the
/// theme on an element instead leaves recycled list rows in the old theme.
///
/// It renders with <see cref="RenderTargetBitmap"/> from inside the app,
/// so it needs no visible desktop: it works on a locked or headless session
/// and in CI, where a screen capture would come back blank. What it cannot
/// show is drawn outside XAML: the system caption buttons and Mica, which
/// are drawn as Mica's base colour for the theme. High contrast is a Windows setting
/// an app cannot turn on for itself, so the run uses whichever contrast theme
/// Windows has, and says so in <c>qa.md</c>.
///
/// A capture is always a demo (<see cref="ShellServices.DemoMode"/>): the
/// services hold registered fixtures and nothing live, and the run refuses to
/// write a single PNG if a live service or a sign-in is present. A page added
/// in a later phase is covered as soon as it is registered in
/// <see cref="ShellPages"/> with its fixtures in
/// <see cref="ShellServices.RegisterDemoFixtures"/>.
/// </summary>
internal static class CaptureHarness
{
    /// <summary>Window sizes in DIPs: the narrowest the toolbar must survive, and a typical desktop.</summary>
    internal static readonly (string Name, int Width, int Height)[] Sizes =
    {
        ("narrow", 960, 720),
        ("wide", 1600, 1000),
    };

    internal static readonly double[] Scales = { 1.0, 1.5 };

    /// <summary>How long a panel gets to load and lay out before it is captured.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(900);

    /// <summary>
    /// <c>--capture-brief</c>: each tab and Settings at each size and scale,
    /// without the pages' own views, the terminal, Recent Activity, the
    /// sign-in popups or the Handbook reader. scripts/winui-qa.ps1 passes it
    /// for an edition with no installer, whose working pages are the ones
    /// FleetMate's full capture already covers.
    /// </summary>
    internal static bool Brief { get; } =
        Environment.GetCommandLineArgs().Any(a => a.Equals("--capture-brief", StringComparison.OrdinalIgnoreCase));

    /// <summary>The directory after <c>--capture</c>, or null when the flag is absent.</summary>
    public static string? DirectoryFromArgs(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count - 1; i++)
            if (args[i].Equals("--capture", StringComparison.OrdinalIgnoreCase)) return Path.GetFullPath(args[i + 1]);
        return null;
    }

    /// <summary>The file name for one capture, e.g. <c>tickets-dark-wide@150.png</c>.</summary>
    internal static string FileName(string panel, ElementTheme theme, string size, double scale) =>
        $"{panel.ToLowerInvariant()}-{theme.ToString().ToLowerInvariant()}-{size}@{(int)Math.Round(scale * 100)}.png";

    public static async Task RunAsync(MainWindow window, string directory)
    {
        Directory.CreateDirectory(directory);

        // The repository is public: a capture shows fixtures or nothing.
        if (Core.Config.DemoMode.CaptureRefusal(App.Services.DemoMode, App.Services.HasLiveSession) is { } refusal)
        {
            Log.Error("[capture] {Reason}", refusal);
            await File.WriteAllTextAsync(Path.Combine(directory, "capture-refused.md"), $"# Capture refused{Environment.NewLine}{Environment.NewLine}{refusal}{Environment.NewLine}");
            Environment.ExitCode = 2;
            Application.Current.Exit();
            return;
        }

        var dark = Application.Current.RequestedTheme == ApplicationTheme.Dark;
        var theme = dark ? ElementTheme.Dark : ElementTheme.Light;
        var report = new StringBuilder();
        var findings = 0;
        var contrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        report.AppendLine($"# {Core.Config.AppEdition.Current.Name} WinUI QA capture")
            .AppendLine()
            .AppendLine($"Captured {DateTime.Now:yyyy-MM-dd HH:mm}. High contrast in Windows: {(contrast ? "on" : "off")}.")
            .AppendLine();

        var panels = window.Tabs.Append(ShellPages.Settings).ToList();

        // One capture: the root at each scale, then what a reviewer would catch by eye.
        async Task CaptureAsync(string name, string sizeName, int width, int height)
        {
            report.AppendLine($"## {name}, {theme}, {sizeName} ({width}x{height})").AppendLine();
            foreach (var scale in Scales)
            {
                var file = FileName(name, theme, sizeName, scale);
                await RenderAsync(window.CaptureRoot, Path.Combine(directory, file), scale, dark);
                report.AppendLine($"![{file}]({file})");
            }
            var issues = await InspectSettledAsync(window);
            findings += issues.Count;
            report.AppendLine();
            if (issues.Count == 0) report.AppendLine("No clipped text or unnamed controls.");
            foreach (var issue in issues) report.AppendLine($"- {issue}");
            report.AppendLine();
        }
        try
        {
            foreach (var (sizeName, width, height) in Sizes)
            {
                window.ResizeForCapture(width, height);
                // A sleeping or small display caps the window below the size
                // asked for; laying the root out at that size anyway keeps the
                // capture true to the window it stands for.
                window.CaptureRoot.Width = width;
                window.CaptureRoot.Height = height;
                window.CaptureRoot.HorizontalAlignment = HorizontalAlignment.Left;
                window.CaptureRoot.VerticalAlignment = VerticalAlignment.Top;
                {
                    foreach (var panel in panels)
                    {
                        window.ShowPanel(panel);
                        await Task.Delay(Settle);
                        // A page with sub-tabs or detail panes captures each of them as well.
                        var views = !Brief && window.CurrentPage is ICaptureViews multi ? multi.CaptureViews : Array.Empty<string>();
                        foreach (var view in views.Prepend(null))
                        {
                            if (view != null)
                            {
                                await ((ICaptureViews)window.CurrentPage!).ShowCaptureViewAsync(view);
                                await Task.Delay(Settle);
                            }
                            await CaptureAsync(view == null ? panel : $"{panel}-{view}", sizeName, width, height);
                        }
                    }
                    if (Brief) continue;

                    // The Agent Terminal over the first tab, split and full
                    // window, on demo mode's fictional sessions.
                    if (window.CapturesTerminal && window.Tabs.Count > 0)
                    {
                        window.ShowPanel(window.Tabs[0]);
                        foreach (var (name, full) in new[] { ("terminal", false), ("terminal-full", true) })
                        {
                            window.ShowTerminalForCapture(full);
                            await Task.Delay(Settle * 2);
                            await CaptureAsync(name, sizeName, width, height);
                        }
                        window.ShowTerminalForCapture(null);
                    }

                    // Recent Activity for each tab that has a feed, and the
                    // Activity Log, which are a flyout and a second window.
                    await Activity.ActivityCaptures.RunAsync(window, Settle, view => CaptureAsync(view, sizeName, width, height));
                    await Activity.AuthPopupCaptures.RunAsync(window, Settle, view => CaptureAsync(view, sizeName, width, height));
                    await Activity.SearchCaptures.RunAsync(window, Settle, view => CaptureAsync(view, sizeName, width, height));

                    // The Handbook reader, which is a window of its own.
                    await Pages.Knowledge.HandbookCaptures.RunAsync(window, Settle, view => CaptureAsync(view, sizeName, width, height));
                }
            }
            report.Insert(0, $"<!-- findings: {findings} -->{Environment.NewLine}");
            await File.WriteAllTextAsync(Path.Combine(directory, $"qa-{theme.ToString().ToLowerInvariant()}.md"), report.ToString());
            Log.Information("[capture] Wrote {Count} panels to {Directory} with {Findings} findings",
                panels.Count * Sizes.Length, directory, findings);
            Environment.ExitCode = 0;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "[capture] The QA capture failed");
            Environment.ExitCode = 1;
        }
        // Closing the window disposes the terminal's WebView2 views before the app exits.
        window.Close();
    }

    private static async Task RenderAsync(FrameworkElement root, string path, double scale, bool dark)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(root, (int)Math.Round(root.ActualWidth * scale), (int)Math.Round(root.ActualHeight * scale));
        var pixels = (await bitmap.GetPixelsAsync()).ToArray();
        OverBackdrop(pixels, dark ? (byte)0x20 : (byte)0xF3);
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96 * scale, 96 * scale, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        await using var file = File.Create(path);
        await stream.AsStreamForRead().CopyToAsync(file);
    }

    /// <summary>
    /// Composite premultiplied BGRA over an opaque grey: where the window is
    /// transparent, Windows would show Mica, which a XAML render cannot.
    /// </summary>
    internal static void OverBackdrop(byte[] bgra, byte grey)
    {
        for (var i = 0; i < bgra.Length; i += 4)
        {
            var a = bgra[i + 3];
            if (a == 255) continue;
            var rest = 255 - a;
            for (var c = 0; c < 3; c++) bgra[i + c] = (byte)(bgra[i + c] + grey * rest / 255);
            bgra[i + 3] = 255;
        }
    }

    /// <summary>
    /// The findings for the window as it stands. Measuring an element can finish
    /// a pending layout, which changes the tree under the walk, so a walk that
    /// fails starts again once the page settles. The last failure still throws.
    /// </summary>
    private static async Task<List<string>> InspectSettledAsync(MainWindow window)
    {
        const int attempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return Inspect(window.CaptureRoot).Concat(TitleBarOverlaps(window)).ToList();
            }
            catch (System.Runtime.InteropServices.COMException ex) when (attempt < attempts)
            {
                Log.Warning("[capture] The page changed while it was being checked ({Error}); trying again", ex.Message);
                await Task.Delay(Settle);
            }
        }
    }

    /// <summary>
    /// What a reviewer would catch by eye: text cut off with an ellipsis, and
    /// buttons a screen reader has no name for. Only visible elements count.
    /// </summary>
    internal static IEnumerable<string> Inspect(DependencyObject root)
    {
        foreach (var element in Descendants(root).OfType<FrameworkElement>())
        {
            if (!IsShown(element)) continue;
            if (element is Widgets.GraphFlowPanel strip && StripClips(strip) is { } clipped)
                yield return $"Graph card clipped by the strip's height cap ({clipped})";
            if (element is TextBlock { IsTextTrimmed: true } text)
                yield return $"Clipped text: \"{Shorten(text.Text)}\" ({Describe(text)})";
            if (element is ButtonBase button && button.Content is not string
                && string.IsNullOrWhiteSpace(AutomationProperties.GetName(button))
                && string.IsNullOrWhiteSpace(AutomationProperties.GetLabeledBy(button)?.ToString()))
            {
                // Content that carries its own text names the button for UI Automation.
                if (!Descendants(button).OfType<TextBlock>().Any(t => !string.IsNullOrWhiteSpace(t.Text)))
                    yield return $"Button with no accessible name ({Describe(button)})";
            }
        }
    }

    /// <summary>
    /// Title-bar items that overlap each other: a search field running under
    /// the tab's own controls, a button drawn over another.
    /// </summary>
    internal static IEnumerable<string> TitleBarOverlaps(MainWindow window)
    {
        var root = window.CaptureRoot;
        var boxes = window.TitleBarItems
            .Where(IsShown)
            .Select(e => (Element: e, Bounds: e.TransformToVisual(root).TransformBounds(
                new Windows.Foundation.Rect(0, 0, e.ActualWidth, e.ActualHeight))))
            .ToList();
        for (var i = 0; i < boxes.Count; i++)
            for (var j = i + 1; j < boxes.Count; j++)
            {
                var overlap = boxes[i].Bounds;
                overlap.Intersect(boxes[j].Bounds);
                // A pixel of shared edge is layout rounding, not an overlap.
                if (!overlap.IsEmpty && overlap.Width > 1 && overlap.Height > 1)
                    yield return $"Title-bar overlap: {Describe(boxes[i].Element)} and {Describe(boxes[j].Element)}";
            }
    }

    /// <summary>
    /// The first card a strip's scroll host cuts through, or null: a card that
    /// starts above the visible bottom edge and ends below it.
    /// </summary>
    private static string? StripClips(Widgets.GraphFlowPanel strip)
    {
        DependencyObject? parent = strip;
        while (parent != null && parent is not ScrollViewer) parent = VisualTreeHelper.GetParent(parent);
        if (parent is not ScrollViewer host || host.ExtentHeight <= host.ViewportHeight + 1) return null;
        var visibleBottom = host.VerticalOffset + host.ViewportHeight;
        foreach (var card in strip.Children.OfType<FrameworkElement>().Where(c => c.Visibility == Visibility.Visible))
        {
            var bounds = card.TransformToVisual(strip).TransformBounds(new Windows.Foundation.Rect(0, 0, card.ActualWidth, card.ActualHeight));
            if (bounds.Top < visibleBottom - 1 && bounds.Bottom > visibleBottom + 1)
                return AutomationProperties.GetName(card) is { Length: > 0 } name ? name : Describe(card);
        }
        return null;
    }

    private static bool IsShown(FrameworkElement element)
    {
        for (DependencyObject? e = element; e != null; e = VisualTreeHelper.GetParent(e))
        {
            if (e is UIElement { Visibility: Visibility.Collapsed }) return false;
            if (e is UIElement { Opacity: 0 }) return false;
        }
        return element.ActualWidth > 0 && element.ActualHeight > 0;
    }

    private static string Describe(FrameworkElement element) =>
        string.IsNullOrEmpty(element.Name) ? element.GetType().Name : $"{element.GetType().Name} {element.Name}";

    private static string Shorten(string text) => text.Length > 60 ? text[..57] + "..." : text;

    /// <summary>
    /// Every element under <paramref name="root"/>, listed in full before any of
    /// them is measured, so measuring one cannot move the rest mid-walk.
    /// </summary>
    private static List<DependencyObject> Descendants(DependencyObject root)
    {
        var found = new List<DependencyObject>();
        Collect(root, found);
        return found;
    }

    private static void Collect(DependencyObject parent, List<DependencyObject> found)
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            found.Add(child);
            Collect(child, found);
        }
    }
}
