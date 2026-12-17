using System.Runtime.InteropServices.WindowsRuntime;
using FleetMate.Core.Links;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services;
using FleetMate.Core.Services.Tickets;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Serilog;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;

namespace FleetMate.WinUI.Controls;

/// <summary>
/// One image from a ticket body, drawn where the HTML put it. The bytes come
/// from <see cref="TdxService.FetchBodyImageAsync"/> (the session only to the
/// TeamDynamix host, anonymously and only from public https hosts elsewhere)
/// or from a <c>data:</c> URI in the body; either must be an image by its
/// first bytes and within the pixel cap. It fits the width without upscaling,
/// caps its height, opens a larger view on click or Enter, and its context
/// menu copies the image or its address, saves it, or opens it in the browser.
/// </summary>
internal sealed class BodyImageView : UserControl
{
    private const double MaxHeightPixels = 360;
    private const long PixelLimit = 50_000_000;

    private readonly TdxBodyImage _image;
    private readonly IReadOnlyList<TdxImageSource> _sources;
    private readonly string _alt;
    private readonly double _size;
    private TdxBodyImageData? _data;
    private Uri? _address;
    private int _attempt;

    public BodyImageView(TdxBodyImage image, IReadOnlyList<TdxImageSource> sources, double size)
    {
        _image = image;
        _sources = sources;
        _size = size;
        _alt = string.IsNullOrWhiteSpace(image.Alt) ? "Image" : image.Alt.Trim();
        HorizontalAlignment = HorizontalAlignment.Left;
        IsTabStop = false;
        ShowLoading();
        Loaded += (_, _) => { if (_data == null) _ = LoadAsync(); };
    }

    private void ShowLoading()
    {
        var holder = new Border
        {
            Width = 220,
            Height = 124,
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
            Child = new ProgressRing { IsActive = true, Width = 24, Height = 24 },
        };
        AutomationProperties.SetName(holder, $"{_alt}, loading");
        Content = holder;
    }

    private async Task LoadAsync()
    {
        var attempt = ++_attempt;
        ShowLoading();
        TdxBodyImageData? loaded = null;
        foreach (var source in _sources)
        {
            loaded = await FetchAsync(source);
            if (loaded != null) break;
        }
        if (attempt != _attempt) return;
        if (loaded == null || !await TryShowAsync(loaded)) ShowFailure();
    }

    private async Task<TdxBodyImageData?> FetchAsync(TdxImageSource source)
    {
        try
        {
            if (source.RemoteUri is { } uri)
            {
                // Demo mode fetches nothing: its images are carried in the body.
                if (App.Services.Tdx is not { } service) return null;
                _address = uri;
                return await service.FetchBodyImageAsync(uri);
            }
            var bytes = source.InlineData.Items.ToArray();
            return TdxImageTypes.Sniff(bytes) is { } type ? new TdxBodyImageData(bytes, type) : null;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[tickets] A body image did not load");
            return null;
        }
    }

    private async Task<bool> TryShowAsync(TdxBodyImageData data)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(data.Bytes.AsBuffer());
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            if ((long)decoder.PixelWidth * decoder.PixelHeight > PixelLimit) return false;
            stream.Seek(0);
            var bitmap = new BitmapImage { DecodePixelWidth = (int)Math.Min(decoder.PixelWidth, 960) };
            await bitmap.SetSourceAsync(stream);

            _data = data;
            var picture = new Image
            {
                Source = bitmap,
                Stretch = Stretch.Uniform,
                MaxWidth = Math.Min(decoder.PixelWidth, 480),
                MaxHeight = Math.Min(decoder.PixelHeight, MaxHeightPixels),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            var border = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"],
                Child = picture,
            };
            var frame = new ContentControl
            {
                Content = border,
                IsTabStop = true,
                UseSystemFocusVisuals = true,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Left,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                ContextFlyout = Menu(),
            };
            AutomationProperties.SetName(frame, _alt);
            AutomationProperties.SetHelpText(frame, "Opens the image larger");
            AutomationProperties.SetAutomationId(frame, "TicketBodyImage");
            ToolTipService.SetToolTip(frame, _alt == "Image" ? "Click to view larger" : _alt);
            frame.Tapped += (sender, e) => { e.Handled = true; _ = PreviewAsync(); };
            frame.KeyDown += (sender, e) =>
            {
                if (e.Key is VirtualKey.Enter or VirtualKey.Space) { e.Handled = true; _ = PreviewAsync(); }
            };
            frame.KeyboardAccelerators.Add(CopyAccelerator());
            Content = frame;
            return true;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[tickets] A body image could not be decoded");
            return false;
        }
    }

    private KeyboardAccelerator CopyAccelerator()
    {
        var accelerator = new KeyboardAccelerator { Key = VirtualKey.C, Modifiers = VirtualKeyModifiers.Control };
        accelerator.Invoked += (sender, e) => { e.Handled = true; _ = CopyAsync(); };
        return accelerator;
    }

    private MenuFlyout Menu()
    {
        var menu = new MenuFlyout();
        var open = new MenuFlyoutItem { Text = "Open Image" };
        open.Click += (_, _) => _ = PreviewAsync();
        var copy = new MenuFlyoutItem { Text = "Copy Image" };
        copy.Click += (_, _) => _ = CopyAsync();
        var save = new MenuFlyoutItem { Text = "Save Image…" };
        save.Click += (_, _) => _ = SaveAsync();
        menu.Items.Add(open);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(copy);
        if (_address is { } address)
        {
            var copyAddress = new MenuFlyoutItem { Text = "Copy Image Address" };
            copyAddress.Click += (_, _) =>
            {
                var package = new DataPackage();
                package.SetText(address.AbsoluteUri);
                Clipboard.SetContent(package);
            };
            menu.Items.Add(copyAddress);
        }
        menu.Items.Add(save);
        if (_address is { } page)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            var browser = new MenuFlyoutItem { Text = "Open in Browser" };
            browser.Click += (_, _) => ExternalBrowser.Open(page.AbsoluteUri);
            menu.Items.Add(browser);
        }
        return menu;
    }

    private async Task CopyAsync()
    {
        if (_data is not { } data) return;
        var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(data.Bytes.AsBuffer());
        stream.Seek(0);
        var package = new DataPackage();
        package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
        Clipboard.SetContent(package);
    }

    private async Task SaveAsync()
    {
        if (_data is not { } data || _image.FileName(data.Bytes) is not { } name) return;
        try
        {
            var extension = "." + data.Type.Extension();
            if (await FilePickers.PickSavePathAsync(name, extension) is not { } path) return;
            await File.WriteAllBytesAsync(path, data.Bytes);
            MarkOfTheWeb.Apply(path, _address?.GetLeftPart(UriPartial.Authority));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[tickets] A body image could not be saved");
        }
    }

    private async Task PreviewAsync()
    {
        if (_data is not { } data || XamlRoot is not { } root) return;
        var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(data.Bytes.AsBuffer());
        stream.Seek(0);
        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        var picture = new Image { Source = bitmap, Stretch = Stretch.Uniform, MaxHeight = Math.Max(root.Size.Height - 220, 200) };
        AutomationProperties.SetName(picture, _alt);
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = _alt,
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            Content = new ScrollViewer
            {
                Content = picture,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                ZoomMode = ZoomMode.Disabled,
            },
        };
        dialog.Resources["ContentDialogMaxWidth"] = 1200d;
        try { await dialog.ShowAsync(); }
        catch (Exception ex) { Log.Debug(ex, "[tickets] The image preview could not open"); }
    }

    private void ShowFailure()
    {
        var text = new TextBlock { Text = "Image couldn't load", FontSize = _size - 1, VerticalAlignment = VerticalAlignment.Center };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(8, 4, 8, 4) };
        panel.Children.Add(text);
        var retry = new HyperlinkButton { Content = "Retry" };
        AutomationProperties.SetName(retry, $"Retry loading {_alt}");
        retry.Click += (_, _) => _ = LoadAsync();
        panel.Children.Add(retry);
        if (_image.RemoteUri is { } uri)
        {
            var browser = new HyperlinkButton { Content = "Open in Browser" };
            AutomationProperties.SetName(browser, $"Open {_alt} in the browser");
            ToolTipService.SetToolTip(browser, uri.AbsoluteUri);
            browser.Click += (_, _) => ExternalBrowser.Open(uri.AbsoluteUri);
            panel.Children.Add(browser);
        }
        AutomationProperties.SetName(panel, $"{_alt} couldn't load");
        Content = panel;
    }
}
