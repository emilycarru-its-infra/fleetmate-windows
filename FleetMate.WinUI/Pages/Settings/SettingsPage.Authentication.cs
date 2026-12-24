using FleetMate.Core.Config;
using FleetMate.Core.Models;
using FleetMate.Core.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Serilog;
using System.ComponentModel;

namespace FleetMate.WinUI.Pages.Settings;

/// <summary>
/// Settings › Authentication, grouped by where each credential comes from: one
/// card per provider (single sign-on, the az sign-in, the gh sign-in, stored
/// credentials) listing the systems that depend on it, drawn from the same
/// <see cref="AuthCards"/> data. Nothing is red, only the
/// status pill is coloured, and there is no sign-out and no signed-in badge:
/// a quiet "Switch Account…" in an overflow menu is the only account control.
/// </summary>
public sealed partial class SettingsPage
{
    private static readonly bool GraphElevated = AuthProviderGrouping.GraphUsesElevation();
    private readonly HashSet<GraphDomain> _startingElevation = new();
    private readonly Dictionary<AuthSystemId, CliSignIn.Outcome> _signInResults = new();
    private readonly Dictionary<CredentialProvider, CliSignIn.Outcome> _cliSignInResults = new();
    private AuthDisplayStatus _reportMateStatus = AuthDisplayStatus.Checking();
    private AuthSystemId? _busySystem;
    private CredentialProvider? _busyProvider;
    private bool _authRebuildQueued;
    private bool _authAttached;

    private Shell.ShellServices Services => App.Services;

    // MARK: - Live updates

    private void AttachAuthUpdates()
    {
        if (_authAttached) return;
        _authAttached = true;
        Services.Auth.PropertyChanged += OnAuthChanged;
        if (Services.Elevation is { } monitor) monitor.Changed += QueueAuthRebuild;
        ElevationSession.CreatingChanged += OnElevationCreating;
    }

    private void DetachAuthUpdates()
    {
        if (!_authAttached) return;
        _authAttached = false;
        Services.Auth.PropertyChanged -= OnAuthChanged;
        if (Services.Elevation is { } monitor) monitor.Changed -= QueueAuthRebuild;
        ElevationSession.CreatingChanged -= OnElevationCreating;
    }

    private void OnAuthChanged(object? sender, PropertyChangedEventArgs e) => QueueAuthRebuild();

    private void OnElevationCreating(GraphDomain domain, bool creating)
    {
        lock (_startingElevation)
        {
            if (creating) _startingElevation.Add(domain);
            else _startingElevation.Remove(domain);
        }
        QueueAuthRebuild();
    }

    private void QueueAuthRebuild()
    {
        if (_authRebuildQueued) return;
        _authRebuildQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _authRebuildQueued = false;
            if (_authAttached) BuildAuthCards();
        });
    }

    private async void RefreshAuthButton_Click(object sender, RoutedEventArgs e) => await RefreshAuthCardsAsync();

    /// <summary>Verify every row. A probe already running (the one at launch) is joined, not repeated.</summary>
    private async Task RefreshAuthCardsAsync()
    {
        BuildAuthCards();
        if (Services.DemoMode) return;
        try
        {
            await Task.WhenAll(
                Services.Auth.ProbeAllAsync(Services.Graph, Services.Tdx, Services.Snipe, Services.DevOpsService),
                CheckReportMateAsync(Services.Config));
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[settings] A sign-in probe failed");
        }
        BuildAuthCards();
    }

    /// <summary>ReportMate has no probe in the auth manager: a token for its audience from the broker is the check.</summary>
    private async Task CheckReportMateAsync(FleetMateConfig config)
    {
        if (!AppEdition.Current.KeepsModule("Reporting") || string.IsNullOrEmpty(config.ReportMateUrl) || !config.ReportMateUsesOidc)
            return;
        _reportMateStatus = AuthDisplayStatus.Checking();
        try
        {
            var source = EntraTokenSource.Shared ?? EntraTokenSource.Configure(config.Graph?.TenantId, config.EntraClientId);
            var token = await source.GetTokenAsync(config.ReportMateOidcAudience!);
            _reportMateStatus = string.IsNullOrEmpty(token) ? AuthDisplayStatus.NeedsSignIn : AuthDisplayStatus.Valid;
        }
        catch (Exception ex)
        {
            _reportMateStatus = AuthDisplayStatus.Failed(ex.Message);
        }
    }

    // MARK: - Cards

    /// <summary>The made-up settings and sign-in state a QA capture draws in place of the app's own.</summary>
    private (FleetMateConfig Config, AuthManager Auth)? _capturedSignIn;

    private static FleetMateConfig LedgineCaptureConfig => new()
    {
        InventoryBackend = "ledgine",
        LedgineUrl = "https://ledgine.example.invalid",
        LedgineOidcAudience = "api://00000000-0000-0000-0000-000000000001",
    };

    /// <summary>Authentication as it reads with Ledgine selected, signed in or refused.</summary>
    private void ShowLedgineSignInForCapture(bool refused)
    {
        var config = LedgineCaptureConfig;
        var auth = new AuthManager(config);
        auth.Update(AuthSystemId.Ledgine, refused
            ? AuthTokenState.Failed("Ledgine refused this sign-in (HTTP 403).")
            : AuthTokenState.Valid("ada@example.invalid"));
        foreach (var system in auth.Systems.Values) system.LastChecked = DateTime.Now.AddMinutes(-12);
        _capturedSignIn = (config, auth);
        ShowSection("Authentication");
        BuildAuthCards();
    }

    private void BuildAuthCards()
    {
        AuthCardsPanel.Children.Clear();
        var (config, auth) = _capturedSignIn ?? (Services.Config, Services.Auth);
        var cards = AuthCards.Build(config, auth, Services.Elevation, GraphElevated,
            IsStartingElevation, _reportMateStatus);
        foreach (var card in cards) AuthCardsPanel.Children.Add(ProviderCard(card));
        NoAuthText.Visibility = Show(cards.Count == 0);
    }

    private bool IsStartingElevation(GraphDomain domain)
    {
        lock (_startingElevation)
            if (_startingElevation.Contains(domain)) return true;
        return Services.Elevation?.StateOf(domain) == ElevationSessionState.Starting;
    }

    private Border ProviderCard(AuthProviderCard data)
    {
        var provider = data.Provider;
        var card = new Border { Style = (Style)Resources["SettingsCardStyle"] };
        AutomationProperties.SetAutomationId(card, $"AuthProvider{provider}");
        var stack = new StackPanel { Spacing = 8 };

        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Glyph(data.Provider.Glyph(), 20, top: 2));

        var body = new StackPanel { Spacing = 2 };
        Grid.SetColumn(body, 1);
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new TextBlock { Text = data.Title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], VerticalAlignment = VerticalAlignment.Center });
        title.Children.Add(Pill(data.StatusLabel, data.StatusTone, spinning: false));
        body.Children.Add(title);
        body.Children.Add(Secondary(data.Summary));
        foreach (var (label, value) in data.Details) AddDetail(body, label, value);
        if (_cliSignInResults.TryGetValue(provider, out var outcome))
            AddDetail(body, outcome.Succeeded ? "Sign-in" : "Sign-in error", outcome.Message);
        if (provider == CredentialProvider.AzureCli && Services.Elevation is { Enabled: true } monitor)
            body.Children.Add(ElevatedSessionsBlock(monitor));
        head.Children.Add(body);

        var actions = ProviderActions(provider, data.Rows);
        Grid.SetColumn(actions, 2);
        head.Children.Add(actions);
        stack.Children.Add(head);

        if (data.ShowsRows && data.Rows.Count > 0)
        {
            var list = new StackPanel { Spacing = 0 };
            for (var i = 0; i < data.Rows.Count; i++)
            {
                if (i > 0) list.Children.Add(new Border { Height = 1, Background = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"], Margin = new Thickness(36, 0, 0, 0) });
                list.Children.Add(SystemRow(data.Rows[i]));
            }
            stack.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = (Brush)Application.Current.Resources["LayerFillColorDefaultBrush"],
                Child = list,
            });
        }
        card.Child = stack;
        return card;
    }

    private FrameworkElement SystemRow(AuthCardRow row)
    {
        var grid = new Grid { Padding = new Thickness(10, 9, 10, 9), ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Glyph(row.Glyph, 14, top: 2));

        var body = new StackPanel { Spacing = 2 };
        Grid.SetColumn(body, 1);
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new TextBlock { Text = row.Name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        title.Children.Add(new TextBlock { Text = row.Method, Style = (Style)Resources["SecondaryCaption"], VerticalAlignment = VerticalAlignment.Center });
        title.Children.Add(Pill(row.Status.Label, row.Status.Tone, row.Status.IsChecking));
        body.Children.Add(title);
        foreach (var (label, value) in row.Details) AddDetail(body, label, value);
        if (row.Status.Kind == AuthDisplayKind.Failed && !string.IsNullOrWhiteSpace(row.Status.Text))
            body.Children.Add(ErrorDetail(row.Status.Text!));
        if (row.Id is { } resultId && _signInResults.TryGetValue(resultId, out var outcome))
            AddDetail(body, outcome.Succeeded ? "Sign-in" : "Sign-in error", outcome.Message);
        if (row.LastChecked is { } checkedAt) AddDetail(body, "Last checked", checkedAt.ToString("t"));
        grid.Children.Add(body);

        if (row.Id is { } id && row.Status.Kind != AuthDisplayKind.NotConfigured)
        {
            var actions = RowActions(id, row.Status);
            Grid.SetColumn(actions, 2);
            grid.Children.Add(actions);
        }
        return grid;
    }

    // MARK: - Actions

    private FrameworkElement RowActions(AuthSystemId id, AuthDisplayStatus status)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Top };
        if (_busySystem == id)
        {
            panel.Children.Add(Busy());
            return panel;
        }
        var signedIn = status.Kind == AuthDisplayKind.Valid;
        var elevated = AuthProviderGrouping.ElevationDomain(id, GraphElevated) != null;
        switch (id)
        {
            case AuthSystemId.DevOps when !signedIn:
                panel.Children.Add(ActionButton("Retry SSO", $"AuthRetry{id}", () => Services.AttemptSilentDevOpsSsoAsync(), id, accent: true));
                break;
            case AuthSystemId.Tdx when !signedIn:
                panel.Children.Add(ActionButton("Sign In", $"AuthSignIn{id}", () => Services.TdxSession.RetryAsync(), id, accent: true));
                break;
            case AuthSystemId.Snipe when !signedIn && !status.IsChecking:
            case AuthSystemId.Ledgine when !signedIn && !status.IsChecking:
            case AuthSystemId.Intune or AuthSystemId.Graph or AuthSystemId.Entra when !signedIn && !status.IsChecking && !elevated:
                // These ride the shared Entra bearer: retry asks the broker again.
                panel.Children.Add(ActionButton("Retry SSO", $"AuthRetry{id}", () =>
                {
                    EntraTokenSource.Shared?.Invalidate();
                    return Task.CompletedTask;
                }, id, accent: true));
                break;
        }
        var recheck = ActionButton("", $"AuthRecheck{id}", () => Task.CompletedTask, id, glyph: "");
        ToolTipService.SetToolTip(recheck, "Re-check status");
        AutomationProperties.SetName(recheck, "Re-check status");
        panel.Children.Add(recheck);
        return panel;
    }

    private FrameworkElement ProviderActions(CredentialProvider provider, IReadOnlyList<AuthCardRow> rows)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Top };
        if (_busyProvider == provider)
        {
            panel.Children.Add(Busy());
            return panel;
        }
        var auth = Services.Auth;
        switch (provider)
        {
            case CredentialProvider.AzureCli:
            {
                var tip = CliSignIn.AzLoginCommandDescription(Services.Config.Graph?.TenantId);
                if (auth.CliAccountsChecked && auth.AzAccount == null)
                {
                    var az = ProviderButton("az login", "AuthAzLogin", provider, rows, RunAzLoginAsync, accent: true);
                    ToolTipService.SetToolTip(az, tip);
                    panel.Children.Add(az);
                }
                else
                {
                    // Changing account is rare and belongs to az: a menu, not a button on the card.
                    var more = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 } };
                    AutomationProperties.SetAutomationId(more, "AuthAzMore");
                    AutomationProperties.SetName(more, "More Azure CLI actions");
                    var item = new MenuFlyoutItem { Text = "Switch Account…" };
                    AutomationProperties.SetAutomationId(item, "AuthAzSwitchAccount");
                    ToolTipService.SetToolTip(item, tip);
                    item.Click += async (_, _) => await RunProviderAsync(provider, rows, RunAzLoginAsync);
                    var flyout = new MenuFlyout();
                    flyout.Items.Add(item);
                    more.Flyout = flyout;
                    panel.Children.Add(more);
                }
                break;
            }
            case CredentialProvider.GitHubCli when auth.CliAccountsChecked && auth.GhAccount == null:
            {
                var gh = ProviderButton("gh auth login", "AuthGhLogin", provider, rows, RunGhLoginAsync, accent: true);
                ToolTipService.SetToolTip(gh, $"Opens a console running {CliSignIn.GhLoginCommand} to finish the GitHub browser sign-in");
                panel.Children.Add(gh);
                break;
            }
        }
        var recheck = ProviderButton("", $"AuthRecheck{provider}", provider, rows, () =>
        {
            _cliSignInResults.Remove(provider);
            return Task.CompletedTask;
        }, glyph: "");
        ToolTipService.SetToolTip(recheck, "Re-check the sign-in and every system that uses it");
        AutomationProperties.SetName(recheck, "Re-check the sign-in and every system that uses it");
        panel.Children.Add(recheck);
        return panel;
    }

    private Button ProviderButton(string label, string id, CredentialProvider provider, IReadOnlyList<AuthCardRow> rows,
        Func<Task> run, bool accent = false, string? glyph = null)
    {
        var button = NewButton(label, id, accent, glyph);
        button.Click += async (_, _) => await RunProviderAsync(provider, rows, run);
        return button;
    }

    /// <summary>Every provider action ends by re-reading the sign-in and every system under it.</summary>
    private async Task RunProviderAsync(CredentialProvider provider, IReadOnlyList<AuthCardRow> rows, Func<Task> run)
    {
        _busyProvider = provider;
        BuildAuthCards();
        try { await run(); }
        catch (Exception ex) { Log.Warning(ex, "[settings] {Provider} sign-in action failed", provider); }
        if (!Services.DemoMode) await RecheckProviderAsync(rows);
        _busyProvider = null;
        BuildAuthCards();
    }

    private Button ActionButton(string label, string automationId, Func<Task> run, AuthSystemId id, bool accent = false, string? glyph = null)
    {
        var button = NewButton(label, automationId, accent, glyph);
        button.Click += async (_, _) =>
        {
            _busySystem = id;
            BuildAuthCards();
            try { if (!Services.DemoMode) await run(); }
            catch (Exception ex) { Log.Warning(ex, "[settings] {System} sign-in action failed", id); }
            if (!Services.DemoMode) await RecheckAsync(id);
            _busySystem = null;
            BuildAuthCards();
        };
        return button;
    }

    private static Button NewButton(string label, string automationId, bool accent, string? glyph)
    {
        var button = new Button { Padding = new Thickness(10, 4, 10, 4), VerticalAlignment = VerticalAlignment.Center };
        if (glyph != null) button.Content = new FontIcon { Glyph = glyph, FontSize = 14 };
        else button.Content = label;
        if (accent) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        AutomationProperties.SetAutomationId(button, automationId);
        return button;
    }

    private static ProgressRing Busy() => new() { IsActive = true, Width = 16, Height = 16, Margin = new Thickness(8, 4, 0, 0) };

    private async Task RecheckAsync(AuthSystemId id)
    {
        try
        {
            await Services.Auth.RecheckAsync(id, Services.Graph, Services.Tdx, Services.Snipe, Services.DevOpsService);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[settings] Re-check of {System} failed", id);
        }
    }

    private async Task RecheckProviderAsync(IReadOnlyList<AuthCardRow> rows)
    {
        await Services.Auth.ProbeCliAccountsAsync();
        await Task.WhenAll(rows.Select(r => r.Id).OfType<AuthSystemId>().Select(RecheckAsync));
        if (rows.Any(r => r.Id == null && r.Name == "ReportMate")) await CheckReportMateAsync(Services.Config);
    }

    private async Task RunAzLoginAsync()
    {
        var outcome = await CliSignIn.AzLoginAsync(Services.Config.Graph?.TenantId);
        _cliSignInResults[CredentialProvider.AzureCli] = outcome;
        if (outcome.Succeeded)
        {
            // A new az session can bring every az-backed system back, and the Azure DevOps fallback with it.
            EntraTokenSource.Shared?.Invalidate();
            await Services.AttemptSilentDevOpsSsoAsync();
        }
    }

    /// <summary>The console hand-off means the app never sees gh finish, so watch for the session for up to three minutes.</summary>
    private Task RunGhLoginAsync()
    {
        var outcome = CliSignIn.GhLoginInConsole();
        _cliSignInResults[CredentialProvider.GitHubCli] = outcome;
        if (!outcome.Succeeded) return Task.CompletedTask;
        _ = WatchForGhSessionAsync();
        return Task.CompletedTask;
    }

    private async Task WatchForGhSessionAsync()
    {
        for (var i = 0; i < 36; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            if (!_authAttached) return;
            await Services.Auth.ProbeCliAccountsAsync();
            if (Services.Auth.GhAccount == null) continue;
            _cliSignInResults.Remove(CredentialProvider.GitHubCli);
            await RecheckAsync(AuthSystemId.GitHub);
            BuildAuthCards();
            return;
        }
    }

    // MARK: - Elevated sessions

    /// <summary>One row per domain container the app rides on: its state, its identity and a Start or Check again action.</summary>
    private FrameworkElement ElevatedSessionsBlock(ElevationMonitor monitor)
    {
        var explainer = ElevationStatusText.Explainer(monitor.TtlHours);
        var block = new StackPanel { Margin = new Thickness(0, 10, 0, 0), Spacing = 4 };
        AutomationProperties.SetAutomationId(block, "ElevatedSessions");
        block.Children.Add(new TextBlock { Text = ElevationStatusText.Title, FontWeight = FontWeights.SemiBold });
        block.Children.Add(Secondary(explainer));
        var list = new StackPanel();
        foreach (var domain in ElevationMonitor.DesktopDomains) list.Children.Add(ElevatedSessionRow(monitor, domain));
        block.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["LayerFillColorDefaultBrush"],
            Child = list,
        });
        return block;
    }

    private FrameworkElement ElevatedSessionRow(ElevationMonitor monitor, GraphDomain domain)
    {
        var state = IsStartingElevation(domain) ? ElevationSessionState.Starting : monitor.StateOf(domain);
        var row = new Grid { Padding = new Thickness(10, 8, 10, 8), ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        AutomationProperties.SetAutomationId(row, $"ElevatedSession{domain.DomainName()}");

        var body = new StackPanel { Spacing = 2 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(new TextBlock { Text = ElevationStatusText.DomainTitle(domain), FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(Pill(ElevationStatusText.StateLabel(state),
            state == ElevationSessionState.Ready ? AuthDisplayTone.Positive : AuthDisplayTone.Inactive,
            spinning: state == ElevationSessionState.Starting));
        body.Children.Add(head);
        body.Children.Add(Secondary(state == ElevationSessionState.Unknown && monitor.ErrorOf(domain) is { } error
            ? $"Not checked: {error}"
            : ElevationStatusText.Detail(state, monitor.ExpiresOf(domain), DateTimeOffset.UtcNow)));
        if (Services.Config.Elevation is { IsConfigured: true } elevation)
        {
            var identity = Secondary($"Runs as {elevation.IdentityPrefix}{domain.DomainName()} (managed identity)");
            identity.FontFamily = new FontFamily("Consolas");
            identity.TextWrapping = TextWrapping.NoWrap;
            identity.TextTrimming = TextTrimming.CharacterEllipsis;
            body.Children.Add(identity);
        }
        row.Children.Add(body);

        if (state != ElevationSessionState.Starting)
        {
            var ready = state == ElevationSessionState.Ready;
            var button = NewButton(ready ? "Check again" : "Start", $"ElevatedSession{domain.DomainName()}Action", accent: false, glyph: null);
            button.VerticalAlignment = VerticalAlignment.Top;
            ToolTipService.SetToolTip(button, ready
                ? "Check this session again"
                : $"Start the {domain.DomainName()} session now, so the next action does not wait for it");
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                if (ready) await monitor.RefreshAsync();
                else await monitor.StartAsync(domain);
                QueueAuthRebuild();
            };
            Grid.SetColumn(button, 1);
            row.Children.Add(button);
        }
        return row;
    }

    // MARK: - Pieces

    /// <summary>Never red: green when verified, orange only where the person has to act. Readable in Light and Dark.</summary>
    private Brush ToneBrush(AuthDisplayTone tone)
    {
        var dark = ActualTheme == ElementTheme.Dark;
        return tone switch
        {
            AuthDisplayTone.Positive => Solid(dark ? (0x6C, 0xCB, 0x5F) : (0x0F, 0x7B, 0x0F)),
            AuthDisplayTone.Attention => Solid(dark ? (0xFC, 0xB9, 0x4B) : (0x9D, 0x5D, 0x00)),
            _ => (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
        static SolidColorBrush Solid((int R, int G, int B) c) => new(ColorHelper.FromArgb(0xFF, (byte)c.R, (byte)c.G, (byte)c.B));
    }

    private FrameworkElement Pill(string label, AuthDisplayTone tone, bool spinning)
    {
        var brush = ToneBrush(tone);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        if (spinning) content.Children.Add(new ProgressRing { IsActive = true, Width = 10, Height = 10 });
        else content.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = brush, VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = brush, VerticalAlignment = VerticalAlignment.Center });
        var pill = new Border
        {
            Background = (Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"],
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = content,
        };
        AutomationProperties.SetName(pill, label);
        return pill;
    }

    private FontIcon Glyph(string glyph, double size, double top = 0)
    {
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = size,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, top, 0, 0),
        };
        icon.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        return icon;
    }

    private TextBlock Secondary(string text) =>
        new() { Text = text, Style = (Style)Resources["SecondaryCaption"], TextWrapping = TextWrapping.Wrap };

    private void AddDetail(Panel panel, string label, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock { Text = label, Style = (Style)Resources["SecondaryCaption"] });
        var text = new TextBlock
        {
            Text = value, FontSize = 12, FontFamily = new FontFamily("Consolas"),
            TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = true,
        };
        ToolTipService.SetToolTip(text, value);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        panel.Children.Add(row);
    }

    /// <summary>A failure in full, wrapped and selectable so it can be copied.</summary>
    private FrameworkElement ErrorDetail(string message)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock { Text = "Error", Style = (Style)Resources["SecondaryCaption"] });
        var text = new TextBlock
        {
            Text = message, FontSize = 12, FontFamily = new FontFamily("Consolas"),
            TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, MaxHeight = 80,
        };
        AutomationProperties.SetName(text, "Error");
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }
}
