using FleetMate.Core.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Serilog;

namespace FleetMate.WinUI;

/// <summary>
/// The elevated sessions in the window chrome, as FleetMate.GUI shows them: a
/// dot on the Authentication button (green when every session is ready, grey
/// when stopped or unchecked, a ring while one starts; never red), a tooltip
/// with one line per session, and the Elevated sessions block in the
/// Authentication flyout with its Check again action.
/// </summary>
public sealed partial class MainWindow
{
    private ElevationMonitor? _elevation;
    private DispatcherQueueTimer? _elevationTick;

    private void InitializeElevationChrome()
    {
        BindElevation();
        // Ready flips to Stopped on time without another az call.
        _elevationTick = DispatcherQueue.CreateTimer();
        _elevationTick.Interval = TimeSpan.FromSeconds(30);
        _elevationTick.Tick += (_, _) => UpdateElevationStatus();
        _elevationTick.Start();
    }

    /// <summary>Follow the current services' monitor; called again after the services are rebuilt.</summary>
    private void BindElevation()
    {
        if (_elevation != null) _elevation.Changed -= OnElevationChanged;
        _elevation = App.Services.Elevation;
        if (_elevation != null) _elevation.Changed += OnElevationChanged;
        UpdateElevationStatus();
    }

    private void OnElevationChanged() => DispatcherQueue.TryEnqueue(UpdateElevationStatus);

    private void UpdateElevationStatus()
    {
        if (_elevation is not { Enabled: true } monitor)
        {
            ElevationDot.Visibility = Visibility.Collapsed;
            ElevationSpinner.IsActive = false;
            ElevationSpinner.Visibility = Visibility.Collapsed;
            ToolTipService.SetToolTip(AuthButton, ElevationStatusText.ShieldTooltipTitle);
            AutomationProperties.SetName(AuthButton, ElevationStatusText.ShieldAccessibleName(ElevationSessionState.Off));
            return;
        }

        var overall = monitor.Overall();
        var tone = ElevationStatusText.DotTone(overall);
        var starting = tone == ElevationDotTone.Blue;
        ElevationSpinner.IsActive = starting;
        ElevationSpinner.Visibility = starting ? Visibility.Visible : Visibility.Collapsed;
        ElevationDot.Visibility = starting ? Visibility.Collapsed : Visibility.Visible;
        ElevationDot.Fill = (Brush)Application.Current.Resources[tone == ElevationDotTone.Green
            ? "SystemFillColorSuccessBrush" : "TextFillColorSecondaryBrush"];
        ToolTipService.SetToolTip(AuthButton, ElevationStatusText.ShieldTooltip(
            ElevationMonitor.DesktopDomains.Select(d => (d, monitor.StateOf(d), monitor.ExpiresOf(d), monitor.ErrorOf(d))),
            monitor.TtlHours, DateTimeOffset.Now));
        AutomationProperties.SetName(AuthButton, ElevationStatusText.ShieldAccessibleName(overall));
        if (ElevatedSessionsPanel.Visibility == Visibility.Visible) UpdateElevatedSessions();
    }

    /// <summary>The Authentication flyout's block: what an elevated session is and where each stands.</summary>
    private void UpdateElevatedSessions()
    {
        if (_elevation is not { Enabled: true } monitor)
        {
            ElevatedSessionsPanel.Visibility = Visibility.Collapsed;
            return;
        }
        ElevatedSessionsPanel.Visibility = Visibility.Visible;
        ElevatedSessionsTitle.Text = ElevationStatusText.Title;
        ElevatedSessionsExplainer.Text = ElevationStatusText.Explainer(monitor.TtlHours);
        ElevatedSessionLines.Children.Clear();
        foreach (var domain in ElevationMonitor.DesktopDomains)
            ElevatedSessionLines.Children.Add(new TextBlock
            {
                Text = ElevationStatusText.DomainLine(domain, monitor.StateOf(domain), monitor.ExpiresOf(domain), monitor.ErrorOf(domain), DateTimeOffset.Now),
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                TextWrapping = TextWrapping.Wrap,
            });
    }

    private async void ElevationCheckButton_Click(object sender, RoutedEventArgs e)
    {
        if (_elevation is not { } monitor) return;
        ElevationCheckButton.IsEnabled = false;
        try { await monitor.PrewarmAsync(); }
        catch (Exception ex) { Log.Warning(ex, "Elevation check failed"); }
        finally { ElevationCheckButton.IsEnabled = true; }
        UpdateElevationStatus();
        UpdateElevatedSessions();
    }
}
