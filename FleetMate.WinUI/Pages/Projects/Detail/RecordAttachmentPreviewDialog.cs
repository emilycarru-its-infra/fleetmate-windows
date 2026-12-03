using FleetMate.Core.Services;
using FleetMate.Core.Services.Projects;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Serilog;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace FleetMate.WinUI.Pages.Projects.Detail;

/// <summary>
/// A read-only preview of one attachment: an image, a text file or a PDF, with
/// Open in Browser (the original address) and Save As. The file is downloaded
/// with <see cref="RecordAttachments"/>'s limits, marked as downloaded from the
/// web, shown here and deleted when the dialog closes. It is never launched.
/// A PDF shows in a browser view with scripts, navigation, new windows and
/// downloads switched off, and it may load only that one local file.
/// </summary>
internal sealed class RecordAttachmentPreviewDialog : ContentDialog
{
    private readonly RecordAttachment _attachment;
    private readonly Func<CancellationToken, Task<StagedRecordAttachment>> _download;
    private readonly CancellationTokenSource _cts = new();
    private readonly ContentControl _content = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly Button _save = new() { Content = "Save As…", IsEnabled = false };
    private StagedRecordAttachment? _staged;
    private WebView2? _pdf;
    private bool _closed;

    public RecordAttachmentPreviewDialog(RecordAttachment attachment, Func<CancellationToken, Task<StagedRecordAttachment>> download)
    {
        _attachment = attachment;
        _download = download;
        Title = attachment.Name;
        CloseButtonText = "Close";
        DefaultButton = ContentDialogButton.Close;
        AutomationProperties.SetAutomationId(this, "ProjectsAttachmentPreview");

        var browser = new Button { Content = "Open in Browser" };
        browser.Click += (_, _) => OpenOriginal();
        _save.Click += async (_, _) => await SaveAsync();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { browser, _save } };

        _content.Content = Status("Loading attachment…");
        var layout = new Grid
        {
            RowSpacing = 12,
            Width = 640,
            Height = 480,
            RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = new GridLength(1, GridUnitType.Star) } },
            Children = { actions, _content },
        };
        Grid.SetRow(_content, 1);
        Content = layout;

        Opened += async (_, _) => await LoadAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            _cts.Cancel();
            _pdf?.Close();
            _pdf = null;
            _staged?.Dispose();
            _staged = null;
        };
    }

    private static TextBlock Status(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        Style = DetailUi.Style("BodyTextBlockStyle"),
    };

    private async Task LoadAsync()
    {
        StagedRecordAttachment? downloaded = null;
        try
        {
            downloaded = await _download(_cts.Token);
            if (_closed) { downloaded.Dispose(); return; }
            _staged = downloaded;
            MarkOfTheWeb.Apply(downloaded.Path, _attachment.OriginalUrl);
            _save.IsEnabled = true;
            var type = downloaded.ContentType;
            var extension = Path.GetExtension(_attachment.Name).ToLowerInvariant();
            var signature = new byte[8];
            await using (var file = File.OpenRead(downloaded.Path)) _ = await file.ReadAsync(signature, _cts.Token);

            if (signature.AsSpan(0, 5).SequenceEqual("%PDF-"u8))
            {
                await ShowPdfAsync(downloaded.Path);
            }
            else if (type.StartsWith("image/", StringComparison.OrdinalIgnoreCase) && type != "image/svg+xml"
                     || extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".tif" or ".tiff")
            {
                await ShowImageAsync(downloaded.Path);
            }
            else if (new FileInfo(downloaded.Path).Length <= 1024 * 1024
                     && (type is "text/plain" or "text/csv" or "application/json" || extension is ".txt" or ".md" or ".log" or ".csv" or ".json" or ".yaml" or ".yml" or ".ini"))
            {
                var text = await File.ReadAllTextAsync(downloaded.Path, _cts.Token);
                if (_closed) return;
                _content.Content = new TextBox
                {
                    Text = text,
                    IsReadOnly = true,
                    AcceptsReturn = true,
                    FontFamily = new FontFamily("Cascadia Code, Consolas"),
                    TextWrapping = TextWrapping.NoWrap,
                };
                ScrollViewer.SetHorizontalScrollBarVisibility((TextBox)_content.Content, ScrollBarVisibility.Auto);
                ScrollViewer.SetVerticalScrollBarVisibility((TextBox)_content.Content, ScrollBarVisibility.Auto);
                AutomationProperties.SetName((TextBox)_content.Content, _attachment.Name);
            }
            else
            {
                _content.Content = Status("Preview is unavailable for this file type. Save it or open the original attachment in your browser.");
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            downloaded?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] Attachment preview failed");
            if (!_closed) _content.Content = Status("This attachment could not be previewed. Open it in your browser or try again.");
        }
    }

    private async Task ShowImageAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        if ((long)decoder.PixelWidth * decoder.PixelHeight > 64_000_000 || decoder.PixelWidth > 16384 || decoder.PixelHeight > 16384)
            throw new InvalidDataException("Image is too large to preview.");
        var bitmap = new BitmapImage { DecodePixelWidth = (int)Math.Min(1600, decoder.PixelWidth) };
        stream.Seek(0);
        await bitmap.SetSourceAsync(stream);
        if (_closed) return;
        var image = new Image { Source = bitmap, Stretch = Stretch.Uniform };
        AutomationProperties.SetName(image, _attachment.Name);
        _content.Content = new ScrollViewer
        {
            Content = image,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            ZoomMode = ZoomMode.Disabled,
        };
    }

    private async Task ShowPdfAsync(string path)
    {
        var web = new WebView2();
        _pdf = web;
        _content.Content = web;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FleetMate", "WebView2-WinUI-Content");
        Directory.CreateDirectory(folder);
        var environment = await CoreWebView2Environment.CreateWithOptionsAsync("", folder, new CoreWebView2EnvironmentOptions());
        await web.EnsureCoreWebView2Async(environment);
        if (_closed) return;
        var core = web.CoreWebView2;
        core.Settings.IsScriptEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        foreach (var pattern in new[] { "http://*", "https://*", "file://*" })
            core.AddWebResourceRequestedFilter(pattern, CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (!RecordAttachments.AllowsLocalResource(e.Request.Uri, path))
                e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "Content-Type: text/plain");
        };
        core.NavigationStarting += (_, e) => e.Cancel = e.Uri != "about:blank" && !RecordAttachments.AllowsLocalResource(e.Uri, path);
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.Navigate(new Uri(path).AbsoluteUri);
    }

    private void OpenOriginal()
    {
        if (Uri.TryCreate(_attachment.OriginalUrl, UriKind.Absolute, out var url) && RecordAttachments.IsWeb(url))
            DetailUi.OpenUrl(url.AbsoluteUri);
    }

    private async Task SaveAsync()
    {
        if (_staged == null) return;
        var name = RecordAttachments.SafeName(_attachment.Name);
        var extension = Path.GetExtension(name);
        var target = await FilePickers.PickSavePathAsync(name, extension.Length > 0 ? extension : ".");
        if (target == null) return;
        try
        {
            File.Copy(_staged.Path, target, overwrite: true);
            if (!MarkOfTheWeb.Apply(target, _attachment.OriginalUrl)) Log.Warning("[projects] Saved attachment could not be marked as downloaded");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] Attachment could not be saved");
            _content.Content = Status("The attachment could not be saved to that location.");
        }
    }
}
