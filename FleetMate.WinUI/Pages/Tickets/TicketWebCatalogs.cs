using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.SignIn;
using FleetMate.Core.Services.Tickets;
using FleetMate.SignIn;
using Microsoft.UI.Dispatching;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// The WinUI app's browser for the two read-only TeamDynamix catalogs (the
/// workflow list and the task templates). The reading itself is Core's
/// (<see cref="TdxWorkflowPickerCatalog"/>, <see cref="TaskTemplateCatalog"/>);
/// this supplies the hidden WebView2 and the UI thread it lives on.
/// </summary>
internal static class TicketWebCatalogs
{
    public static TdxWorkflowPickerCatalog WorkflowList(TdxConfig config, DispatcherQueue queue) =>
        new(config, async () =>
        {
            var browser = await HiddenSignInBrowser.CreateAsync();
            browser.Core.DownloadStarting += (_, e) => e.Cancel = true;
            return browser;
        }, new QueueThread(queue));

    public static Task<IReadOnlyList<TaskTemplateChoice>> TaskTemplates(TdxConfig config, int ticketId, CancellationToken ct) =>
        TaskTemplateCatalog.LoadAsync(config, ticketId, async () => await HiddenSignInBrowser.CreateAsync(), ct);

    private sealed class QueueThread(DispatcherQueue queue) : IBrowserThread
    {
        public bool IsCurrent => queue.HasThreadAccess;

        public Task<T> RunAsync<T>(Func<Task<T>> work)
        {
            var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!queue.TryEnqueue(async () =>
            {
                try { source.TrySetResult(await work()); }
                catch (Exception ex) { source.TrySetException(ex); }
            }))
            {
                source.TrySetException(new InvalidOperationException("The window is closing."));
            }
            return source.Task;
        }
    }
}
