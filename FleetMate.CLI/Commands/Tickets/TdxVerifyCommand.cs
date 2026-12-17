using System.CommandLine;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using Spectre.Console;

namespace FleetMate.Commands.Tickets;

/// <summary>
/// <c>tdx verify</c> and <c>tdx login</c>. Both sign in as the person at the keyboard through the
/// app's own sign-in: the session FleetMate saved for this Windows account when it is still good,
/// otherwise one silent attempt. No token is ever printed, and the app's saved session is never
/// replaced or removed from here.
/// </summary>
internal static class TdxVerifyCommand
{
    public static Command CreateVerify(TdxService? tdx, TdxConfig? config)
    {
        var command = new Command("verify", "Check that every TDX action the app performs still works");
        var ticketOption = new Option<int?>("--ticket", "Ticket ID to read during the checks. Defaults to the newest ticket found.");
        var writeOption = new Option<int?>("--write",
            "Exercise write paths against this ticket ID (updates its title to its current value, posts a comment, and replies to that comment).");
        var yesOption = new Option<bool>("--yes", "Skip the confirmation prompt before write checks.");
        var jsonOption = new Option<bool>(new[] { "--json", "-j" }, "Output as JSON");
        command.AddOption(ticketOption);
        command.AddOption(writeOption);
        command.AddOption(yesOption);
        command.AddOption(jsonOption);

        command.SetHandler(async (ticket, write, yes, json) =>
        {
            if (tdx == null || config == null) { TdxCommand.EnsureConfigured(null); Environment.ExitCode = 1; return; }
            if (!await tdx.SignInSilentlyAsync())
            {
                AnsiConsole.MarkupLine("[red]Silent TeamDynamix sign-in failed. The command was not run.[/]");
                Environment.ExitCode = 1;
                return;
            }

            var api = new TdxVerifyApi(tdx, config);
            var checks = await TdxVerification.RunReadChecksAsync(api, ticket);

            if (write is { } writeTicket)
            {
                if (!Confirmed(writeTicket, yes))
                {
                    AnsiConsole.MarkupLine("[yellow]Write checks skipped.[/]");
                    Report(checks, json);
                    return;
                }
                await TdxVerification.RunWriteChecksAsync(api, writeTicket, checks);
            }
            else if (!json)
            {
                AnsiConsole.MarkupLine("[yellow]Write paths not checked. Re-run with --write <ticketId> to include them.[/]");
            }
            Report(checks, json);
        }, ticketOption, writeOption, yesOption, jsonOption);
        return command;
    }

    public static Command CreateLogin(TdxService? tdx)
    {
        var command = new Command("login", "Sign in to TeamDynamix silently");
        var refreshOption = new Option<bool>("--refresh", "Skip the saved session and retry silent SSO");
        command.AddOption(refreshOption);

        command.SetHandler(async refresh =>
        {
            if (tdx == null) { TdxCommand.EnsureConfigured(null); Environment.ExitCode = 1; return; }
            if (!await tdx.SignInSilentlyAsync(ignoreSaved: refresh) || !tdx.IsSsoAuthenticated)
            {
                AnsiConsole.MarkupLine("[red]Silent TeamDynamix sign-in is unavailable.[/]");
                Environment.ExitCode = 1;
                return;
            }
            AnsiConsole.WriteLine($"Signed in to TeamDynamix as {tdx.AuthenticatedUserName ?? "the current user"}.");
        }, refreshOption);
        return command;
    }

    /// <summary>
    /// Asks before changing a ticket on the live service desk. The question goes to the error stream, so
    /// <c>--json</c> output stays clean, and no answer (input that is not a terminal) is a no.
    /// </summary>
    private static bool Confirmed(int ticketId, bool yes)
    {
        if (yes) return true;
        Console.Error.WriteLine();
        Console.Error.WriteLine(TdxVerification.WriteWarning(ticketId));
        Console.Error.WriteLine();
        Console.Error.Write("Continue? [y/N] ");
        var answer = Console.ReadLine()?.Trim().ToLowerInvariant();
        return answer is "y" or "yes";
    }

    private static void Report(IReadOnlyCollection<TdxVerifyCheck> checks, bool json)
    {
        if (json)
        {
            Console.WriteLine(TdxVerification.ToJson(checks));
        }
        else
        {
            AnsiConsole.MarkupLine("\n[bold]TDX API verification[/]\n");
            var width = checks.Select(c => c.Name.Length).DefaultIfEmpty(20).Max();
            foreach (var check in checks)
            {
                var mark = check.Passed ? "[green]PASS[/]" : "[red]FAIL[/]";
                AnsiConsole.MarkupLine($"  {mark}  {Markup.Escape(check.Name.PadRight(width))}  [dim]{Markup.Escape(check.Call)}[/]");
                AnsiConsole.MarkupLine($"        [dim]{Markup.Escape(check.Detail)}[/]");
            }
            var summary = Markup.Escape(TdxVerification.Summary(checks));
            AnsiConsole.MarkupLine("\n" + (TdxVerification.Failures(checks) == 0 ? $"[green bold]{summary}[/]" : $"[red bold]{summary}[/]") + "\n");
        }
        if (TdxVerification.Failures(checks) > 0) Environment.ExitCode = 1;
    }
}
