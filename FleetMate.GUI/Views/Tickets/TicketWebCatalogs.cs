using System.Windows;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.SignIn;
using FleetMate.Core.Services.Tickets;
using FleetMate.GUI.Views.Shared;

namespace FleetMate.GUI.Views.Tickets;

/// <summary>
/// The WPF app's browser for the two read-only TeamDynamix catalogs (workflow
/// list, task templates). The reading itself is Core's
/// (<see cref="TdxWorkflowPickerCatalog"/>, <see cref="TaskTemplateCatalog"/>);
/// this supplies the hidden WebView2 and the UI thread it lives on.
/// </summary>
internal static class TicketWebCatalogs
{
    public static TdxWorkflowPickerCatalog WorkflowList(TdxConfig config) =>
        new(config, async () =>
        {
            var browser = await HiddenWebView.CreateAsync();
            browser.Core.DownloadStarting += (_, e) => e.Cancel = true;
            return browser;
        }, new DispatcherThread());

    public static Task<IReadOnlyList<TaskTemplateChoice>> TaskTemplates(TdxConfig config, int ticketId, CancellationToken ct) =>
        TaskTemplateCatalog.LoadAsync(config, ticketId, async () => await HiddenWebView.CreateAsync(), ct);

    private sealed class DispatcherThread : IBrowserThread
    {
        public bool IsCurrent => Application.Current?.Dispatcher is not { } dispatcher || dispatcher.CheckAccess();

        public Task<T> RunAsync<T>(Func<Task<T>> work) =>
            Application.Current!.Dispatcher.InvokeAsync(work).Task.Unwrap();
    }
}
