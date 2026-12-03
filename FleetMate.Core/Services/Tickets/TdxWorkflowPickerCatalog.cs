using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.SignIn;
using Serilog;

namespace FleetMate.Core.Services.Tickets;

/// <summary>
/// The workflows TeamDynamix offers for a ticket, read from its own Reassign
/// Workflow page in a never-shown browser (<see cref="TdxWorkflowPicker"/>).
///
/// The browser uses the sign-in profile, so the page opens in the operator's
/// own TeamDynamix web session, the one the hidden sign-in left behind. Nothing
/// about that session changes here: no sign-in page is answered, no window can
/// open, no cookie leaves the browser, and the form is never submitted. Only a
/// document that is exactly the asked-for ticket's picker, on the configured
/// origin, is read, and only its workflow drop-down. Anything else — a sign-in
/// page, an error page, a page without the drop-down, no answer in time — is a
/// failure the operator sees, never an empty list.
///
/// Every call reads the page afresh; nothing is cached. The browser itself is
/// the app's: it is handed in as a factory, so the WPF and WinUI apps share
/// this reading.
/// </summary>
public sealed class TdxWorkflowPickerCatalog : ITicketWorkflowCatalog
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Redirects the page may follow before it is given up on. Enough for a
    /// session renewal that completes by itself; a chain that needs an answer
    /// stops at its first page and times out instead.
    /// </summary>
    public const int MaxNavigations = 12;

    private readonly TdxConfig _config;
    private readonly Func<Task<ISignInHost>> _createBrowser;
    private readonly IBrowserThread? _thread;
    private readonly TimeSpan _timeout;
    private readonly SemaphoreSlim _one = new(1, 1);

    public TdxWorkflowPickerCatalog(TdxConfig config, Func<Task<ISignInHost>> createBrowser, IBrowserThread? thread, TimeSpan? timeout = null)
    {
        _config = config;
        _createBrowser = createBrowser;
        _thread = thread;
        _timeout = timeout ?? DefaultTimeout;
    }

    public async Task<IReadOnlyList<TdxWorkflowChoice>> GetAssignableWorkflowsAsync(int ticketId, CancellationToken ct = default)
    {
        var page = TdxWorkflowPicker.PageUrl(_config, ticketId)
            ?? throw new TdxWorkflowException("No TeamDynamix web address is configured, so its workflow list cannot be read.");

        var thread = _thread
            ?? throw new TdxWorkflowException("The workflow list can only be read while the app is running.");
        // The browser lives on the UI thread.
        if (!thread.IsCurrent)
            return await thread.RunAsync(() => GetAssignableWorkflowsAsync(ticketId, ct));

        await _one.WaitAsync(ct);
        try
        {
            return await ReadAsync(page, ticketId, ct);
        }
        finally
        {
            _one.Release();
        }
    }

    private async Task<IReadOnlyList<TdxWorkflowChoice>> ReadAsync(Uri page, int ticketId, CancellationToken ct)
    {
        ISignInHost browser;
        try
        {
            browser = await _createBrowser();
        }
        catch (Exception ex)
        {
            Log.Warning("[tdx] Workflow list for ticket {Id}: browser did not start ({Kind})", ticketId, ex.GetType().Name);
            throw new TdxWorkflowException("The workflow list could not be read: the browser it needs did not start.", null, ex);
        }

        var done = new TaskCompletionSource<IReadOnlyList<TdxWorkflowChoice>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var navigations = 0;
        string? stoppedAt = null;

        using (browser)
        {
            browser.NavigationStarting += starting =>
            {
                // Web pages only, and not without end.
                if (!Uri.TryCreate(starting.Uri, UriKind.Absolute, out var next) || next.Scheme != Uri.UriSchemeHttps
                    || ++navigations > MaxNavigations)
                {
                    starting.Cancel = true;
                    done.TrySetException(new TdxWorkflowException(
                        "TeamDynamix did not open its workflow list. Your TeamDynamix web session may have expired; sign in to TeamDynamix again and retry."));
                }
            };
            browser.NavigationCompleted += async (isSuccess, _) =>
            {
                if (done.Task.IsCompleted) return;
                var source = browser.Source;
                if (!TdxWorkflowPicker.IsPickerPage(page, source))
                {
                    // Somewhere on the way, or a page that is not the picker:
                    // never read. Only its path is kept for the failure.
                    stoppedAt = Uri.TryCreate(source, UriKind.Absolute, out var at) ? at.AbsolutePath : null;
                    return;
                }
                if (!isSuccess)
                {
                    var status = (browser as IBrowserNavigationStatus)?.LastHttpStatusCode ?? 0;
                    done.TrySetException(new TdxWorkflowException(status is 401 or 403
                        ? "You do not have permission to change the workflow on this ticket."
                        : $"TeamDynamix could not show its workflow list for ticket {ticketId}{(status > 0 ? $" (HTTP {status})" : "")}.",
                        status > 0 ? status : null));
                    return;
                }
                try
                {
                    var answer = await browser.ExecuteScriptAsync(TdxWorkflowPicker.ReadOptionsScript);
                    // The page may have moved on while the script ran.
                    if (!TdxWorkflowPicker.IsPickerPage(page, browser.Source)) return;
                    done.TrySetResult(TdxWorkflowPicker.ParseOptions(answer));
                }
                catch (Exception ex)
                {
                    done.TrySetException(ex as TdxWorkflowException
                        ?? new TdxWorkflowException("The workflow list could not be read from TeamDynamix.", null, ex));
                }
            };

            browser.Navigate(page.ToString());

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_timeout);
            var finished = await Task.WhenAny(done.Task, Task.Delay(Timeout.Infinite, timeout.Token));
            if (finished == done.Task)
            {
                try
                {
                    var choices = await done.Task;
                    Log.Information("[tdx] Workflow list for ticket {Id}: {Count} choices", ticketId, choices.Count);
                    return choices;
                }
                catch (TdxWorkflowException)
                {
                    Log.Warning("[tdx] Workflow list for ticket {Id} not read", ticketId);
                    throw;
                }
            }
        }

        ct.ThrowIfCancellationRequested();
        Log.Warning("[tdx] Workflow list for ticket {Id}: no picker page in time (stopped at {Path})", ticketId, stoppedAt ?? "start");
        throw new TdxWorkflowException(
            "TeamDynamix did not show its workflow list in time. Your TeamDynamix web session may have expired; sign in to TeamDynamix again and retry.");
    }
}
