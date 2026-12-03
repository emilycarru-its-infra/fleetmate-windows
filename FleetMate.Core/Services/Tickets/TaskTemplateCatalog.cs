using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.SignIn;
using Serilog;

namespace FleetMate.Core.Services.Tickets;

/// <summary>
/// Reads the task templates TeamDynamix offers for a ticket from its own Add
/// Task Template page, in a never-shown browser that uses the signed-in web
/// session's profile. The page is only read — the script reads the
/// <c>#ddlTaskTemplate</c> options and nothing else — and never submitted.
/// A sign-in page, an error page or a page without the list is a failure,
/// never an empty catalog. Call on the browser's thread (the UI thread).
/// </summary>
public static class TaskTemplateCatalog
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(25);

    public static async Task<IReadOnlyList<TaskTemplateChoice>> LoadAsync(
        TdxConfig config, int ticketId, Func<Task<ISignInHost>> createBrowser, CancellationToken ct, TimeSpan? timeout = null)
    {
        var page = TdxTaskTemplatePicker.PageUrl(config, ticketId)
                   ?? throw new TdxTicketTaskException("No HTTPS TeamDynamix web address is configured, so the task template list cannot be read.");

        ISignInHost browser;
        try
        {
            browser = await createBrowser();
        }
        catch (Exception ex)
        {
            Log.Warning("[tdx] Tasks: could not start the hidden browser for the template list ({Kind})", ex.GetType().Name);
            throw new TdxTicketTaskException("FleetMate could not start its browser to read the task template list.", null, ex);
        }

        using (browser)
        {
            var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            browser.NavigationCompleted += (isSuccess, status) =>
            {
                if (done.Task.IsCompleted) return;
                // Only the page asked for is read. Anything else — a step of
                // the single sign-on chain, a sign-in or error page — is never
                // read; if the page is not reached in time the read fails.
                if (!isSuccess || !TdxTaskTemplatePicker.IsPickerPage(page, browser.Source)) return;
                _ = ReadAsync();

                async Task ReadAsync()
                {
                    try
                    {
                        done.TrySetResult(await browser.ExecuteScriptAsync(TdxTaskTemplatePicker.ReadOptionsScript));
                    }
                    catch (Exception ex)
                    {
                        done.TrySetException(ex);
                    }
                }
            };

            browser.Navigate(page.ToString());
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout ?? DefaultTimeout);
            var finished = await Task.WhenAny(done.Task, Task.Delay(Timeout.Infinite, limit.Token));
            ct.ThrowIfCancellationRequested();
            if (finished != done.Task)
            {
                Log.Information("[tdx] Tasks: the template page for ticket {Ticket} was not reached signed in", ticketId);
                throw new TdxTicketTaskException(
                    "TeamDynamix's task template page did not open signed in. Sign in to TeamDynamix again, then retry.");
            }

            string answer;
            try
            {
                answer = await done.Task;
            }
            catch (Exception ex)
            {
                Log.Warning("[tdx] Tasks: reading the template list failed ({Kind})", ex.GetType().Name);
                throw new TdxTicketTaskException("FleetMate could not read TeamDynamix's task template list.", null, ex);
            }
            return TdxTaskTemplatePicker.ParseOptions(answer);
        }
    }
}
