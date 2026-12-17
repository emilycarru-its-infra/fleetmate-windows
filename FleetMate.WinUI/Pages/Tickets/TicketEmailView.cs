using FleetMate.Core.Config;
using FleetMate.Core.Links;
using FleetMate.Core.Models.Tickets;
using FleetMate.WinUI.Controls;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Serilog;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// An Inbox comment drawn as the notification email, in place under its row.
///
/// The comment is untrusted HTML, so the view is held to the Mac's policy
/// (<see cref="TicketEmailPage"/>): the page's own policy allows no scripts,
/// frames, forms or fetches; page scripts, downloads, new windows, host
/// objects, web messages, context menus and developer tools are off; the only
/// navigation allowed is the page's own first load; and a clicked link is
/// refused in the view and opened in the browser through
/// <see cref="ExternalBrowser"/>, which accepts only web addresses. The view
/// is made only when an email is opened, and sized to its page (the page is
/// measured by a script the app runs, which works with page scripts off).
///
/// When the WebView2 runtime cannot start, and in a QA capture, which cannot
/// draw one, the comment shows through <see cref="RichBodyView"/> instead.
/// </summary>
public sealed class TicketEmailView : UserControl
{
    public static readonly DependencyProperty HtmlProperty = DependencyProperty.Register(
        nameof(Html), typeof(string), typeof(TicketEmailView), new PropertyMetadata(null, (d, _) => ((TicketEmailView)d).Show()));

    public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(
        nameof(Body), typeof(TdxRichBody), typeof(TicketEmailView), new PropertyMetadata(null, (d, _) => ((TicketEmailView)d).Show()));

    public static readonly DependencyProperty FallbackTextProperty = DependencyProperty.Register(
        nameof(FallbackText), typeof(string), typeof(TicketEmailView), new PropertyMetadata("", (d, _) => ((TicketEmailView)d).Show()));

    public static readonly DependencyProperty TrustedOriginProperty = DependencyProperty.Register(
        nameof(TrustedOrigin), typeof(string), typeof(TicketEmailView), new PropertyMetadata(null));

    public static readonly DependencyProperty RemoteImagesProperty = DependencyProperty.Register(
        nameof(RemoteImages), typeof(bool), typeof(TicketEmailView), new PropertyMetadata(false));

    private static Task<CoreWebView2Environment>? _environment;
    private WebView2? _web;
    private string? _loaded;
    private bool _initialLoadPending;
    private bool _unavailable;
    private bool _starting;

    public TicketEmailView()
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Visibility = Visibility.Collapsed;
        AutomationProperties.SetName(this, "Email");
        Unloaded += (_, _) => Release();
    }

    /// <summary>The complete page to show (<see cref="TicketEmailPage.Build"/>), or null while the email is closed.</summary>
    public string? Html
    {
        get => (string?)GetValue(HtmlProperty);
        set => SetValue(HtmlProperty, value);
    }

    /// <summary>The comment as formatted blocks, for when the page cannot be drawn.</summary>
    public TdxRichBody? Body
    {
        get => (TdxRichBody?)GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    /// <summary>The TeamDynamix origin whose images load without asking; read when the browser makes a request.</summary>
    public string? TrustedOrigin
    {
        get => (string?)GetValue(TrustedOriginProperty);
        set => SetValue(TrustedOriginProperty, value);
    }

    /// <summary>The reader asked for remote images in this email.</summary>
    public bool RemoteImages
    {
        get => (bool)GetValue(RemoteImagesProperty);
        set => SetValue(RemoteImagesProperty, value);
    }

    public string FallbackText
    {
        get => (string)GetValue(FallbackTextProperty);
        set => SetValue(FallbackTextProperty, value);
    }

    private static bool IsCapture => CaptureHarness.DirectoryFromArgs(System.Environment.GetCommandLineArgs()) != null;

    /// <summary>
    /// One environment for every email. Its data folder is the user's own (unpackaged, the default beside the exe is not
    /// writable) and is emptied when the first email opens, so no cookie or cache from a remote image outlives the run.
    /// </summary>
    private static Task<CoreWebView2Environment> SharedEnvironment()
    {
        return _environment ??= Create();

        static Task<CoreWebView2Environment> Create()
        {
            // Each edition has its own: emptying a shared one would pull it from under the other app.
            var folder = Path.Combine(AppEdition.Current.LocalAppDataDirectory, "WebView2-Email-WinUI");
            try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
            catch (Exception ex) { Log.Debug(ex, "Inbox email data folder could not be cleared"); }
            Directory.CreateDirectory(folder);
            return CoreWebView2Environment.CreateWithOptionsAsync(null, folder, new CoreWebView2EnvironmentOptions()).AsTask();
        }
    }

    private void Show()
    {
        if (Html is not { Length: > 0 } page)
        {
            Visibility = Visibility.Collapsed;
            Release();
            return;
        }
        Visibility = Visibility.Visible;
        if (IsCapture || _unavailable)
        {
            ShowFallback();
            return;
        }
        if (_web is { CoreWebView2: not null } && _loaded == page) return;
        _ = LoadAsync(page);
    }

    private async Task LoadAsync(string page)
    {
        if (_starting) { _loaded = null; return; }
        _starting = true;
        try
        {
            if (_web == null)
            {
                // Sized before it has a page, so an open row never draws a blank gap and then jumps.
                var web = new WebView2 { DefaultBackgroundColor = Microsoft.UI.Colors.Transparent, Height = 120 };
                AutomationProperties.SetName(web, "Email");
                AutomationProperties.SetAutomationId(web, "TicketsInboxEmailView");
                _web = web;
                Content = web;
                await web.EnsureCoreWebView2Async(await SharedEnvironment());
                Harden(web.CoreWebView2);
            }
            if (_web?.CoreWebView2 is not { } core) return;
            // The row may have been closed, or recycled for another comment, while the view started.
            if (Html is not { Length: > 0 } current) return;
            _loaded = current;
            _initialLoadPending = true;
            var theme = ActualTheme == ElementTheme.Dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
            core.Profile.PreferredColorScheme = theme;
            core.NavigateToString(current);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Inbox email: WebView2 failed to start; showing the comment as formatted text");
            _unavailable = true;
            Release();
            ShowFallback();
        }
        finally
        {
            _starting = false;
        }
        if (Html is { Length: > 0 } now && now != _loaded && !_unavailable) await LoadAsync(now);
    }

    private void Harden(CoreWebView2 core)
    {
        var settings = core.Settings;
        settings.IsScriptEnabled = false;
        settings.IsWebMessageEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;

        core.NavigationStarting += (_, e) =>
        {
            switch (TicketEmailPage.Decide(e.Uri, _initialLoadPending, e.IsUserInitiated))
            {
                case TicketEmailNavigation.Allow:
                    _initialLoadPending = false;
                    break;
                case TicketEmailNavigation.OpenInBrowser:
                    e.Cancel = true;
                    ExternalBrowser.Open(e.Uri);
                    break;
                default:
                    e.Cancel = true;
                    break;
            }
        };
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (e.IsUserInitiated && ExternalBrowser.IsWeb(e.Uri)) ExternalBrowser.Open(e.Uri);
        };
        core.DownloadStarting += (_, e) =>
        {
            e.Cancel = true;
            e.Handled = true;
        };
        // The page's policy states the image rule; this holds it at the browser too, so it does not rest on the tag.
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (TicketEmailPage.AllowsRequest(e.Request.Uri, TrustedOrigin, RemoteImages)) return;
            e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
        };
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.NavigationCompleted += async (_, e) =>
        {
            if (!e.IsSuccess || _web?.CoreWebView2 is not { } live) return;
            try
            {
                var measured = TicketEmailPage.ParseMeasured(await live.ExecuteScriptAsync(TicketEmailPage.MeasureScript));
                if (_web != null) _web.Height = TicketEmailPage.FitHeight(measured);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Inbox email could not be measured");
            }
        };
    }

    private void ShowFallback()
    {
        _web = null;
        _loaded = null;
        Content = new RichBodyView { Body = Body, FallbackText = FallbackText };
    }

    /// <summary>Close the browser view; a closed email holds no browser process.</summary>
    private void Release()
    {
        var web = _web;
        _web = null;
        _loaded = null;
        _initialLoadPending = false;
        Content = null;
        try { web?.Close(); }
        catch (Exception ex) { Log.Debug(ex, "Inbox email view did not close cleanly"); }
    }
}
