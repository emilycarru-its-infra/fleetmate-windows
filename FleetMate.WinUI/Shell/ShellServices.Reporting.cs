using FleetMate.Core.Links;
using FleetMate.Core.Models.Reporting;
using FleetMate.Core.Reporting;
using Serilog;

namespace FleetMate.WinUI.Shell;

/// <summary>
/// The Reporting tab's data: ReportMate's device list, read through the
/// shared <see cref="ReportMateService"/> (built by the Devices services), or
/// fictional devices in a demo. The list also feeds global search.
///
/// <code>
/// await App.Services.LoadReportingDevicesAsync();
/// var devices = App.Services.ReportingDevices;
/// </code>
/// </summary>
public sealed partial class ShellServices
{
    private Task? _reportingLoad;
    private DateTime? _reportingLoadedAt;

    /// <summary>A loaded list is reused for five minutes, as the ReportMate dashboard does.</summary>
    private static readonly TimeSpan ReportingFresh = TimeSpan.FromMinutes(5);

    /// <summary>ReportMate's devices, archived ones left out; empty until read.</summary>
    public IReadOnlyList<Device> ReportingDevices { get; private set; } = Array.Empty<Device>();

    /// <summary>Why the list could not be read, in the words Settings uses; null when it could.</summary>
    public string? ReportingError { get; private set; }

    /// <summary>Whether the Reporting tab has anything to read: ReportMate is set up, or a demo is serving fixtures.</summary>
    public bool ReportingConfigured => ReportMateService != null || (DemoMode && ReportingDevices.Count > 0);

    /// <summary>The ReportMate web dashboard's address, for links that should open in a browser; null when there is none.</summary>
    public string? ReportingUrl => DemoMode || !ReportingSetup.IsUsableUrl(Config.ReportMateUrl) ? null : Config.ReportMateUrl;

    /// <summary>A <c>reportmate://</c> page a link asked for, waiting for the Reporting page.</summary>
    public string? PendingReportingPage { get; set; }

    public event Action? ReportingLinkRequested;

    public void RequestReportingLink(FleetMateLink.Reporting link)
    {
        PendingReportingPage = link.ToReportMateUrl();
        ReportingLinkRequested?.Invoke();
    }

    /// <summary>Demo mode's fixture (registered in App): fictional ReportMate devices.</summary>
    public void SeedReportingDemo()
    {
        ReportingDevices = ReportingDemoData.Devices(DateTime.UtcNow);
        _reportingLoadedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Read the device list unless a fresh copy is held (<paramref name="force"/>
    /// reads it anyway). Concurrent callers share one read.
    /// </summary>
    public Task LoadReportingDevicesAsync(bool force = false)
    {
        if (DemoMode || ReportMateService is not { } service) return Task.CompletedTask;
        if (_reportingLoad is { IsCompleted: false } running) return running;
        if (!force && _reportingLoadedAt is { } at && DateTime.UtcNow - at < ReportingFresh) return Task.CompletedTask;
        return _reportingLoad = LoadReportingCoreAsync(service, force);
    }

    private async Task LoadReportingCoreAsync(Core.Services.Reporting.ReportMateService service, bool force)
    {
        using var loading = TrackCacheLoad("Reporting");
        try
        {
            var devices = await Task.Run(() => service.GetDevicesAsync(force));
            PostToUi(() =>
            {
                ReportingDevices = devices;
                ReportingError = null;
                _reportingLoadedAt = DateTime.UtcNow;
                NotifyCacheChanged("Reporting");
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[reporting] ReportMate devices failed to load");
            var hint = ReportingSetupHint.Text(ReportingSetup.IsUsableUrl(Config.ReportMateUrl),
                Config.ReportMateUsesOidc ? Config.ReportMateOidcAudience : null, ex.Message);
            PostToUi(() =>
            {
                ReportingError = hint;
                NotifyCacheChanged("Reporting");
            });
        }
    }
}
