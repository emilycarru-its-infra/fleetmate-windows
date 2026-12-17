using System.CommandLine;
using FleetMate.Core.Config;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;
using Spectre.Console;

namespace FleetMate.Commands.Projects;

/// <summary>
/// <c>devops queries</c> and <c>devops test</c>: the Shared Queries the Projects page renders, and an
/// end-to-end connectivity check. Both use the app's Azure DevOps service and its sign-in, so a
/// token is acquired the way the app acquires it and is never printed.
/// </summary>
internal static class DevOpsQueriesCommand
{
    /// <summary>
    /// The service to use: the configured one, or one built from just an organization so a
    /// missing project can be discovered. Null, with the reason printed, when none can be made.
    /// </summary>
    private static AzureDevOpsService? Open(AzureDevOpsService? configured, AzureDevOpsConfig? config, out bool owned)
    {
        owned = false;
        if (configured != null) return configured;
        if (config == null || string.IsNullOrWhiteSpace(config.Organization))
        {
            AnsiConsole.MarkupLine("[red]Azure DevOps is not configured.[/]");
            AnsiConsole.MarkupLine("Set the organization in your config file (~/.fleetmate/config.yaml), then sign in.");
            return null;
        }
        owned = true;
        return new AzureDevOpsService(config);
    }

    public static Command CreateQueries(AzureDevOpsService? adoService, AzureDevOpsConfig? config)
    {
        var command = new Command("queries", "List and run Shared Queries (the same view the app's Projects list renders)");
        var queryArgument = new Argument<string?>("query", () => null, "Query name (substring) or GUID to run; omit to list all queries");
        var runAllOption = new Option<bool>("--run-all", "Run every shared query and show row counts");
        var jsonOption = new Option<bool>(new[] { "--json", "-j" }, "Output as JSON");
        command.AddArgument(queryArgument);
        command.AddOption(runAllOption);
        command.AddOption(jsonOption);

        command.SetHandler(async (needle, runAll, json) =>
        {
            var service = Open(adoService, config, out var owned);
            if (service == null) { Environment.ExitCode = 1; return; }
            try
            {
                await RunQueriesAsync(service, config, needle, runAll, json);
            }
            finally
            {
                if (owned) service.Dispose();
            }
        }, queryArgument, runAllOption, jsonOption);
        return command;
    }

    private static async Task RunQueriesAsync(AzureDevOpsService service, AzureDevOpsConfig? config, string? needle, bool runAll, bool json)
    {
        if (!await service.VerifyAuthAsync())
        {
            AnsiConsole.MarkupLine("[red]Silent Azure DevOps sign-in failed. The command was not run.[/]");
            Environment.ExitCode = 1;
            return;
        }
        if (config != null && string.IsNullOrWhiteSpace(config.Project))
            config.Project = await service.DiscoverProjectAsync();

        var queries = await service.GetSharedQueriesAsync();

        if (needle != null)
        {
            var match = DevOpsCliText.ResolveQuery(needle, queries);
            if (match == null)
            {
                AnsiConsole.MarkupLine($"[red]No shared query matches '{Markup.Escape(needle)}'[/]");
                Environment.ExitCode = 1;
                return;
            }
            var run = await service.RunStoredQueryAsync(match.Id);
            if (run == null)
            {
                AnsiConsole.MarkupLine($"[red]The query '{Markup.Escape(match.Name)}' could not be run.[/]");
                Environment.ExitCode = 1;
                return;
            }
            if (json) Console.WriteLine(DevOpsCliText.RowsJson(run));
            else PrintRows(match, run);
            return;
        }

        if (runAll)
        {
            AnsiConsole.MarkupLine($"\n[bold]Shared Queries \u2014 full run[/] ({queries.Count} queries)\n");
            foreach (var q in queries)
            {
                var run = await service.RunStoredQueryAsync(q.Id);
                if (run == null) AnsiConsole.MarkupLine($"  [red]ERR[/]   {Markup.Escape(q.Name)}: the query could not be run");
                else AnsiConsole.MarkupLine(Markup.Escape(DevOpsCliText.RunAllLine(q, run)));
            }
            AnsiConsole.WriteLine();
            return;
        }

        if (json)
        {
            Console.WriteLine(DevOpsCliText.QueryListJson(queries));
            return;
        }
        AnsiConsole.MarkupLine($"\n[bold]Shared Queries[/] ({queries.Count} total)\n");
        AnsiConsole.MarkupLine("[underline]" + Markup.Escape(DevOpsCliText.QueryListHeader()) + "[/]");
        foreach (var q in queries) AnsiConsole.MarkupLine(Markup.Escape(DevOpsCliText.QueryListLine(q)));
        AnsiConsole.WriteLine();
    }

    private static void PrintRows(AdoSharedQuery query, StoredQueryRun run)
    {
        AnsiConsole.MarkupLine($"\n[bold]{Markup.Escape(DevOpsCliText.RunHeading(query, run))}[/]\n");
        foreach (var row in run.Rows)
        {
            var c = DevOpsCliText.Cells(row);
            var state = Markup.Escape(c.State);
            if (DevOpsCliText.StateColor(c.State) is { } color) state = $"[{color}]{state}[/]";
            var line = $"  {Markup.Escape(c.Id)} {Markup.Escape(c.Type)} {state} {c.Indent}{Markup.Escape(c.Title)}";
            if (c.Assignee is { } who) line += $"  [dim]\u2192 {Markup.Escape(who)}[/]";
            AnsiConsole.MarkupLine(line);
        }
        if (run.Truncated) AnsiConsole.MarkupLine($"\n[yellow]{Markup.Escape(DevOpsCliText.TruncatedNote(run))}[/]");
        AnsiConsole.WriteLine();
    }

    public static Command CreateTest(AzureDevOpsService? adoService, AzureDevOpsConfig? config)
    {
        var command = new Command("test", "Test Azure DevOps connectivity end-to-end (sign-in \u2192 discovery \u2192 WIQL)");
        var verboseOption = new Option<bool>(new[] { "--verbose" }, "Show verbose output");
        command.AddOption(verboseOption);

        command.SetHandler(async verbose =>
        {
            var service = Open(adoService, config, out var owned);
            if (service == null) { Environment.ExitCode = 1; return; }
            try
            {
                if (!await RunTestAsync(service, config, verbose)) Environment.ExitCode = 1;
            }
            finally
            {
                if (owned) service.Dispose();
            }
        }, verboseOption);
        return command;
    }

    private static void Step(string title) => AnsiConsole.MarkupLine("\n[cyan bold]" + Markup.Escape(title) + "[/]");

    private static async Task<bool> RunTestAsync(AzureDevOpsService service, AzureDevOpsConfig? config, bool verbose)
    {
        AnsiConsole.MarkupLine("[bold]Azure DevOps End-to-End Test[/]");
        AnsiConsole.WriteLine(new string('\u2500', 40));

        var org = config?.Organization ?? "";
        var configProject = config?.Project ?? "";
        Step("1. Configuration");
        AnsiConsole.MarkupLine("   Organization: " + (org.Length == 0 ? "[red](not set)[/]" : $"[green]{Markup.Escape(org)}[/]"));
        AnsiConsole.MarkupLine("   Project:      " + (configProject.Length == 0 ? "[yellow](will auto-discover)[/]" : $"[green]{Markup.Escape(configProject)}[/]"));
        AnsiConsole.MarkupLine("   Tenant ID:    " + Markup.Escape(string.IsNullOrWhiteSpace(config?.TenantId) ? "organizations (default)" : config!.TenantId!));
        if (org.Length == 0)
        {
            AnsiConsole.MarkupLine("\n[red]No organization configured. Set azureDevOps.organization in the config file[/]");
            return false;
        }

        Step("2. Token Acquisition");
        var probe = await service.ProbeTokenAsync();
        if (!probe.Acquired)
        {
            AnsiConsole.MarkupLine("   [red][[ERROR]] Token acquisition failed: no Azure DevOps token could be acquired[/]");
            AnsiConsole.MarkupLine("   [yellow]Sign in to Windows with your work account, then run this again[/]");
            return false;
        }
        AnsiConsole.MarkupLine("   [green]+ Access token acquired (via the Windows sign-in broker)[/]");
        AnsiConsole.MarkupLine($"   User:       {Markup.Escape(probe.UserName ?? "unknown")}");
        AnsiConsole.MarkupLine($"   Expires in: {probe.ExpiresInSeconds ?? 0}s");

        Step("3. API Auth Verification");
        var authOk = await service.VerifyAuthAsync();
        AnsiConsole.MarkupLine("   Auth status: " + (authOk ? "[green]OK[/]" : "[red]FAILED[/]"));
        if (!authOk) return false;

        Step("4. Projects");
        var projects = await service.ListProjectsAsync();
        if (projects.Count == 0)
        {
            AnsiConsole.MarkupLine($"   [red][[ERROR]] No projects found in org '{Markup.Escape(org)}'[/]");
            return false;
        }
        foreach (var p in projects) AnsiConsole.MarkupLine($"   \u2022 {Markup.Escape(p.Name)} ({Markup.Escape(p.State ?? "?")})");

        string resolvedProject;
        if (configProject.Length == 0)
        {
            AnsiConsole.MarkupLine("   Auto-discovering project...");
            var discovered = await service.DiscoverProjectAsync();
            if (discovered == null)
            {
                AnsiConsole.MarkupLine("   [red][[ERROR]] Discovery failed[/]");
                return false;
            }
            resolvedProject = discovered;
            AnsiConsole.MarkupLine($"   [green]+ Using discovered project: '{Markup.Escape(resolvedProject)}'[/]");
        }
        else
        {
            resolvedProject = configProject;
            AnsiConsole.MarkupLine($"   [green]Using configured project: '{Markup.Escape(resolvedProject)}'[/]");
        }

        Step("5. Work Items (org-level WIQL)");
        const string wiql = "SELECT [System.Id] FROM WorkItems WHERE [System.State] <> 'Closed' AND [System.State] <> 'Done' AND [System.State] <> 'Removed' ORDER BY [System.ChangedDate] DESC";
        if (verbose) AnsiConsole.MarkupLine("   WIQL: " + Markup.Escape(wiql));
        var items = await service.QueryWorkItemsAsync(wiql, orgLevel: true);
        AnsiConsole.MarkupLine($"   [green]{items.Count} active work items across all projects[/]");
        foreach (var group in items.GroupBy(i => i.Fields?.TeamProject ?? "unknown").OrderBy(g => g.Key, StringComparer.Ordinal))
            AnsiConsole.MarkupLine($"   \u2022 {Markup.Escape(group.Key)}: {group.Count()} items");
        if (items.Count > 0)
        {
            AnsiConsole.WriteLine();
            foreach (var item in items.Take(10))
            {
                var f = item.Fields;
                AnsiConsole.MarkupLine($"   #{item.Id} [[{Markup.Escape(f?.TeamProject ?? "?")}/{Markup.Escape(f?.WorkItemType ?? "?")}]] [cyan]{Markup.Escape(f?.State ?? "?")}[/] {Markup.Escape(f?.Title ?? "(no title)")} \u2192 [dim]{Markup.Escape(f?.AssignedTo?.DisplayName ?? "unassigned")}[/]");
            }
            if (items.Count > 10) AnsiConsole.MarkupLine($"   ... and {items.Count - 10} more");
        }

        if (config != null) config.Project = resolvedProject;

        Step("6. Sprints");
        try
        {
            var sprints = await service.GetSprintsAsync(forceRefresh: true);
            AnsiConsole.MarkupLine($"   {sprints.Count} sprints found");
            if (sprints.FirstOrDefault(s => s.IsCurrent) is { } current)
                AnsiConsole.MarkupLine($"   [green]Current: {Markup.Escape(string.IsNullOrEmpty(current.Name) ? "unknown" : current.Name)}[/]");
            if (verbose)
                foreach (var s in sprints)
                    AnsiConsole.MarkupLine($"   \u2022 {Markup.Escape(s.Name)}" + (s.IsCurrent ? " [green]\u2190 current[/]" : ""));
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"   [yellow][[WARNING]] Could not load sprints: {Markup.Escape(ex.Message)}[/]");
        }

        AnsiConsole.WriteLine("\n" + new string('\u2500', 40));
        AnsiConsole.MarkupLine("[green bold]+ All checks passed![/]");
        AnsiConsole.MarkupLine($"  Org:      {Markup.Escape(org)}");
        AnsiConsole.MarkupLine($"  Project:  {Markup.Escape(resolvedProject)}");
        AnsiConsole.MarkupLine($"  Projects: {Markup.Escape(string.Join(", ", projects.Select(p => p.Name)))}");
        AnsiConsole.MarkupLine($"  Items:    {items.Count} active work items across all projects");
        return true;
    }
}
