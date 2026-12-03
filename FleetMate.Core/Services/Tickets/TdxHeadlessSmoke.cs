using System.Text.Json;
using FleetMate.Core.Models.Tickets;

namespace FleetMate.Core.Services.Tickets;

/// <summary>
/// The <c>--headless-tdx-sso</c> check the desktop smoke script runs: sign in
/// to TeamDynamix as the Windows user with nothing on screen, read the ticket
/// list once, and report one JSON object. Exit code 0 means signed in and
/// readable, 1 anything else. The app supplies the sign-in (its hidden
/// browser), so the same report comes from either shell.
/// </summary>
public static class TdxHeadlessSmoke
{
    public const string Argument = "--headless-tdx-sso";

    public static bool IsRequested(IEnumerable<string> args) =>
        args.Contains(Argument, StringComparer.OrdinalIgnoreCase);

    /// <param name="tdx">The configured service, or null when TeamDynamix is not set up.</param>
    /// <param name="baseUrl">The configured TeamDynamix address.</param>
    /// <param name="signIn">Runs the silent sign-in chain for the address.</param>
    /// <param name="verify">Reads the ticket list and returns its size; the service's own check when null.</param>
    /// <returns>The exit code and the JSON to print.</returns>
    public static async Task<(int ExitCode, string Json)> RunAsync(TdxService? tdx, string? baseUrl,
        Func<string, Task<TdxSsoResult>> signIn, Func<TdxService, Task<int>>? verify = null)
    {
        var exitCode = 1;
        object payload;
        try
        {
            if (tdx == null || string.IsNullOrWhiteSpace(baseUrl))
                throw new InvalidOperationException("TeamDynamix is not configured");

            var result = await signIn(baseUrl);
            if (!result.Success || string.IsNullOrEmpty(result.Token))
                throw new InvalidOperationException(result.Error ?? "Silent Windows SSO did not produce a TeamDynamix token");

            tdx.SetSsoToken(result.Token, result.Expiry, result.UserEmail, result.UserName);
            var ticketCount = await (verify ?? (s => s.VerifyTicketAccessAsync()))(tdx);
            payload = new
            {
                system = "TeamDynamix",
                status = "ok",
                detail = $"SSO as {result.UserName ?? result.UserEmail ?? "operator"}; ticket API readable",
                records = ticketCount
            };
            exitCode = 0;
        }
        catch (Exception ex)
        {
            payload = new
            {
                system = "TeamDynamix",
                status = "failed",
                detail = ex.Message.Split('\r', '\n')[0]
            };
        }

        return (exitCode, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    }
}
