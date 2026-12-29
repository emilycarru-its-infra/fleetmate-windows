using System.CommandLine;
using System.Text.Json;
using FleetMate.Core.Models.Devices;
using FleetMate.Core.Models.Inventory;
using FleetMate.Core.Services;
using FleetMate.Core.Services.Inventory;
using Spectre.Console;

namespace FleetMate.Commands.Devices;

/// <summary>
/// Fleet reset — the whole re-provisioning operation for one machine or a whole
/// lab, in one command.
///
/// This exists because doing it by hand is where the mistakes live. Re-imaging a
/// shared endpoint is a reset plus a directory cleanup, and skipping the second
/// half leaves an orphaned Entra device object that fails the machine's next
/// OOBE at "Registering your device for mobile management" — long after the
/// technician has walked away.
/// </summary>
public static class WipeCommand
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// Batch ceiling. A targeting mistake — a location typo that matches every
    /// asset, an empty filter — should stop at a refusal, not wipe a campus.
    /// </summary>
    private const int DefaultMaxTargets = 25;

    private enum ResetMode { AutopilotReset, Factory, Retire }

    /// <param name="inventory">
    /// The selected inventory backend (Snipe-IT or Ledgine) that <c>--location</c>
    /// and <c>--model</c> read; null when it has no address.
    /// </param>
    public static Command Create(GraphService? graphService, IInventoryAssetSource? inventory)
    {
        var command = new Command("wipe",
            "Reset devices back to OOBE and clean up the records that block re-enrollment (DESTRUCTIVE)");

        var serialsArg = new Argument<string[]>(name: "serials",
            description: "One or more device serial numbers")
        { Arity = ArgumentArity.ZeroOrMore };
        // A mistyped flag must not become a target. Every option here takes two
        // dashes, and a single-dash spelling such as `-confirm` falls through to
        // this positional argument, where it reads as one more serial: the dry
        // run then prints a row for "-confirm" with no directory records, and
        // the operator reads that as the tool failing to act rather than as a
        // typo that kept it a dry run.
        serialsArg.AddValidator(result =>
        {
            var message = FlagLikeSerialError(result.Tokens.Select(t => t.Value), LongOptionNames(command));
            if (message != null) result.ErrorMessage = message;
        });

        var locationOption = new Option<string?>(aliases: ["--location", "-l"],
            description: "Target every inventory asset (Snipe-IT or Ledgine) at this location (name or id)");
        var modelOption = new Option<string?>(aliases: ["--model"],
            description: "Target every inventory asset (Snipe-IT or Ledgine) of this model (name or id)");
        var fileOption = new Option<string?>(aliases: ["--file"],
            description: "Read serials from a file, one per line");

        var modeOption = new Option<string>(aliases: ["--mode", "-m"],
            getDefaultValue: () => "autopilot-reset",
            description: "autopilot-reset (keeps OS + enrollment), factory (full reinstall), retire (unenroll only)");
        var keepUserDataOption = new Option<bool>(aliases: ["--keep-user-data"],
            description: "Keep user data (rarely wanted on shared devices)");

        var recordsOnlyOption = new Option<bool>(aliases: ["--records-only"],
            description: "Skip the reset; only clean directory records for the resolved targets");
        var includeAutopilotEntraOption = new Option<bool>(aliases: ["--include-autopilot-entra"],
            description: "Also delete the Entra object each AutoPilot identity is registered to. OOBE then fails until the hardware hash is re-registered");

        var maxOption = new Option<int>(aliases: ["--max"],
            getDefaultValue: () => DefaultMaxTargets,
            description: $"Refuse batches larger than this (default {DefaultMaxTargets})");
        var confirmOption = new Option<bool>(aliases: ["--confirm"],
            description: "Required to actually act; without it this is a dry run");
        var acceptSnipeListOption = new Option<bool>(aliases: ["--accept-snipe-list"],
            description: "Required with --confirm when --location or --model read their targets from Snipe-IT, whose list may no longer be kept up to date");
        var jsonOption = new Option<bool>(aliases: ["--json"], description: "Output as JSON");

        command.AddArgument(serialsArg);
        foreach (var o in new Option[] { locationOption, modelOption, fileOption, modeOption,
                                         keepUserDataOption, recordsOnlyOption, includeAutopilotEntraOption,
                                         maxOption, confirmOption, acceptSnipeListOption, jsonOption })
            command.AddOption(o);

        command.SetHandler(async (context) =>
        {
            var serials = context.ParseResult.GetValueForArgument(serialsArg);
            var location = context.ParseResult.GetValueForOption(locationOption);
            var model = context.ParseResult.GetValueForOption(modelOption);
            var file = context.ParseResult.GetValueForOption(fileOption);
            var modeText = context.ParseResult.GetValueForOption(modeOption)!;
            var keepUserData = context.ParseResult.GetValueForOption(keepUserDataOption);
            var recordsOnly = context.ParseResult.GetValueForOption(recordsOnlyOption);
            var includeAutopilotEntra = context.ParseResult.GetValueForOption(includeAutopilotEntraOption);
            var max = context.ParseResult.GetValueForOption(maxOption);
            var confirm = context.ParseResult.GetValueForOption(confirmOption);
            var acceptSnipeList = context.ParseResult.GetValueForOption(acceptSnipeListOption);
            var json = context.ParseResult.GetValueForOption(jsonOption);

            if (graphService == null)
            {
                AnsiConsole.MarkupLine("[red]Intune is not configured.[/] Run [cyan]fleetmate login[/] first.");
                context.ExitCode = 1;
                return;
            }

            if (!TryParseMode(modeText, out var mode))
            {
                AnsiConsole.MarkupLine($"[red]Unknown mode '{Markup.Escape(modeText)}'.[/] Use autopilot-reset, factory or retire.");
                context.ExitCode = 1;
                return;
            }


            var targets = await ResolveTargetsAsync(serials, location, model, file, inventory);

            // Ledgine could not pin the location or model down: nothing is wiped,
            // not even the serials given alongside it.
            if (targets == null)
            {
                context.ExitCode = 1;
                return;
            }

            if (targets.Count == 0)
            {
                AnsiConsole.MarkupLine("[yellow]No targets resolved.[/] Pass serials, or --location/--model/--file.");
                context.ExitCode = 1;
                return;
            }

            // Targets read from Snipe-IT are only as current as Snipe-IT is. Say
            // so on every run, on stderr so --json stays parseable, and refuse
            // to act on them until the operator has said the list was read.
            var fromInventory = !string.IsNullOrEmpty(location) || !string.IsNullOrEmpty(model);
            if (SnipeListCheck(inventory?.Backend, fromInventory, confirm, acceptSnipeList) is { } snipeList)
            {
                foreach (var line in snipeList.Lines) Console.Error.WriteLine(line);
                if (snipeList.Refused)
                {
                    if (json)
                        Console.WriteLine(JsonSerializer.Serialize(new
                        {
                            Error = "snipe-list-not-accepted",
                            Message = snipeList.Lines[^1],
                        }, JsonOptions));
                    context.ExitCode = 1;
                    return;
                }
            }

            if (targets.Count > max)
            {
                AnsiConsole.MarkupLine($"[red]{targets.Count} targets exceeds the --max ceiling of {max}.[/]");
                AnsiConsole.MarkupLine("[dim]Narrow the targeting, or raise --max deliberately.[/]");
                context.ExitCode = 1;
                return;
            }

            // Read every target's record state up front: it is both the dry-run
            // report and the "why did this one fail" answer.
            var states = new List<GraphService.DeviceRecordState>();
            await AnsiConsole.Status().Spinner(Spinner.Known.Dots)
                .StartAsync($"Reading records for {targets.Count} device(s)...", async ctx =>
                {
                    foreach (var serial in targets)
                        states.Add(await graphService.GetDeviceRecordStateAsync(serial));
                });

            // Stop before printing anything if the reads did not reach Graph.
            // Every absent record would otherwise render as "none"/"missing", and
            // an empty fleet state is indistinguishable from a clean one: it reads
            // as "nothing to do here" for a machine that is fully enrolled.
            var unreadable = states.Where(s => s.LookupFailed).ToList();
            if (unreadable.Count > 0)
            {
                if (json)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        Error = "lookup-failed",
                        Message = "Could not read device records; no state is reported and nothing was changed.",
                        Detail = unreadable[0].LookupError,
                        Serials = unreadable.Select(s => s.Serial),
                    }, JsonOptions));
                    context.ExitCode = 1;
                    return;
                }

                AnsiConsole.MarkupLine($"[red]Could not read records for {unreadable.Count} of {states.Count} device(s).[/]");
                AnsiConsole.MarkupLine("[dim]Not showing device state: a failed lookup reports every record as absent, which is indistinguishable from a machine that is already clean.[/]");
                AnsiConsole.WriteLine();
                AnsiConsole.MarkupLine($"[dim]{Markup.Escape(unreadable[0].LookupError ?? "reason unavailable")}[/]");
                AnsiConsole.WriteLine();
                AnsiConsole.MarkupLine("[yellow]This is usually an elevation problem, not a device problem.[/] Check [cyan]az login[/], then retry.");
                context.ExitCode = 1;
                return;
            }

            // A serial that matches several records, or isn't a serial at all,
            // is refused outright: choosing one is a guess.
            var refused = states.Where(s => s.TargetRefusal != null).ToList();
            if (refused.Count > 0)
            {
                if (json)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        Error = "ambiguous-target",
                        Message = "Some targets do not resolve to exactly one record; nothing was changed.",
                        Targets = refused.Select(s => new { s.Serial, Reason = s.TargetRefusal }),
                    }, JsonOptions));
                    context.ExitCode = 1;
                    return;
                }
                foreach (var s in refused)
                    AnsiConsole.MarkupLine($"[red]Refused[/] {Markup.Escape(s.TargetRefusal!)}");
                AnsiConsole.MarkupLine("[yellow]Nothing was changed.[/]");
                context.ExitCode = 1;
                return;
            }

            if (!confirm)
            {
                if (json)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        DryRun = true,
                        Mode = recordsOnly ? "records-only" : modeText,
                        Targets = states
                    }, JsonOptions));
                    return;
                }

                DisplayPlan(states, recordsOnly ? "records-only" : modeText, mode == ResetMode.AutopilotReset, recordsOnly);
                AnsiConsole.WriteLine();
                AnsiConsole.MarkupLine($"[yellow]Dry run.[/] Re-run with [cyan]--confirm[/] to act on {states.Count} device(s).");
                return;
            }

            var results = new List<object>();
            var failures = 0;
            var changed = 0;
            var inertOrphans = 0;

            foreach (var state in states)
            {
                var serial = state.Serial;
                var actions = new List<string>();
                var acted = false;
                var resetSent = false;

                if (!recordsOnly)
                {
                    if (state.Intune == null)
                    {
                        // Nothing to send the reset to. Not an error when the
                        // point is to clean up after a machine already wiped.
                        actions.Add("reset skipped: no Intune record");
                        AnsiConsole.MarkupLine($"[yellow]{serial}[/] no Intune record — no reset can be sent");
                    }
                    else
                    {
                        var reset = mode switch
                        {
                            ResetMode.AutopilotReset => await graphService.AutopilotResetDeviceAsync(state.Intune.Id, keepUserData, confirmed: true),
                            ResetMode.Factory => await graphService.WipeDeviceAsync(state.Intune.Id, keepEnrollmentData: false, keepUserData: keepUserData, confirmed: true),
                            _ => await graphService.RetireDeviceAsync(state.Intune.Id, confirmed: true),
                        };

                        if (reset.Success)
                        {
                            actions.Add($"{modeText} sent");
                            acted = true;
                            resetSent = true;
                            AnsiConsole.MarkupLine($"[green]{serial}[/] {modeText} sent to {Markup.Escape(state.Intune.DeviceName)}");
                        }
                        else
                        {
                            failures++;
                            actions.Add($"{modeText} FAILED: {reset.Message}");
                            AnsiConsole.MarkupLine($"[red]{serial}[/] {modeText} failed: {Markup.Escape(reset.Message ?? "unknown error")}");
                        }
                    }
                }

                // Cleanup is not optional: a reset that leaves stale directory records
                // behind fails the machine's next OOBE and wedges the Enrollment
                // Status Page, long after whoever sent it has walked away.
                GraphService.RecordCleanupResult? cleaned = null;
                if (!recordsOnly && state.Intune != null && !resetSent)
                {
                    // The reset failed, so the device is still enrolled and in use;
                    // deleting its records now would strand it.
                    actions.Add("cleanup skipped: reset was not sent");
                }
                else if (resetSent && mode == ResetMode.AutopilotReset)
                {
                    // AutoPilot Reset returns the device enrolled to its bound
                    // records, so only the stale twins go.
                    cleaned = await graphService.CleanStaleEntraTwinsAsync(state, confirmed: true);
                }
                else
                {
                    cleaned = await graphService.CleanDeviceRecordsAsync(serial, confirmed: true,
                        includeAutopilotEntraObject: includeAutopilotEntra);
                }

                if (cleaned != null)
                {
                    foreach (var d in cleaned.Deleted)
                    {
                        actions.Add($"deleted {d}");
                        acted = true;
                        AnsiConsole.MarkupLine($"[green]{serial}[/] deleted {Markup.Escape(d)}");
                    }
                    foreach (var e in cleaned.Errors)
                    {
                        failures++;
                        actions.Add($"cleanup FAILED: {e}");
                        AnsiConsole.MarkupLine($"[red]{serial}[/] {Markup.Escape(e)}");
                    }
                    foreach (var kept in cleaned.RetainedEntraDeviceIds)
                    {
                        actions.Add($"kept AutoPilot-bound Entra device {kept}");
                        AnsiConsole.MarkupLine($"[dim]{serial} kept Entra device {Markup.Escape(kept)}: the AutoPilot identity is registered to it[/]");
                    }
                    if (cleaned.Deleted.Count == 0 && cleaned.Errors.Count == 0)
                        AnsiConsole.MarkupLine($"[dim]{serial} no stale records to remove[/]");
                    foreach (var twinName in cleaned.ResyncRisk)
                    {
                        actions.Add($"warning: {twinName} was synced from on-prem AD and returns until its computer object is removed");
                        AnsiConsole.MarkupLine($"[yellow]{serial}[/] {Markup.Escape(twinName)} came from on-prem AD. Remove its computer object, or Entra Connect re-creates the twin on the next sync.");
                    }
                }

                if (acted) changed++;
                else if (state.Intune == null && !recordsOnly) inertOrphans++;

                results.Add(new { Serial = serial, Actions = actions, Changed = acted });
            }

            if (json)
                Console.WriteLine(JsonSerializer.Serialize(new { Mode = modeText, Changed = changed, Results = results }, JsonOptions));

            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine(OutcomeSummary(changed, failures, states.Count));
            if (failures > 0) context.ExitCode = 1;

            if (inertOrphans > 0)
            {
                AnsiConsole.MarkupLine($"[yellow]{inertOrphans} device(s) had no Intune record, so no reset reached them.[/]");
                AnsiConsole.MarkupLine("[dim]A leftover Entra object is what fails a machine's next OOBE at \"Registering your device for mobile management\". Clear it with[/] [cyan]--records-only[/][dim].[/]");
            }
        });

        return command;
    }

    private static bool TryParseMode(string text, out ResetMode mode)
    {
        switch (text.ToLowerInvariant().Replace("_", "-"))
        {
            case "autopilot-reset": case "autopilot": case "reset": mode = ResetMode.AutopilotReset; return true;
            case "factory": case "wipe": mode = ResetMode.Factory; return true;
            case "retire": case "unenroll": mode = ResetMode.Retire; return true;
            default: mode = ResetMode.AutopilotReset; return false;
        }
    }

    /// <summary>
    /// Build the target serial list from every targeting option given, as a
    /// deduplicated union. Inventory targeting resolves through Snipe-IT, which
    /// is where "the machines in that lab" is actually recorded.
    /// </summary>
    /// <summary>
    /// The error for a serial that is really a flag, or null when every serial
    /// looks like a serial. Names the double-dash form so the fix is in the
    /// message, not in the help text.
    /// </summary>
    public static string? FlagLikeSerialError(IEnumerable<string> serials, IEnumerable<string> optionNames)
    {
        var bad = serials.FirstOrDefault(s => s.StartsWith('-'));
        if (bad == null) return null;

        var name = bad.TrimStart('-');
        // The candidates come from the command itself, so adding an option can
        // never leave the suggestion behind.
        var known = optionNames.ToArray();
        // Exact, then prefix, then a short edit distance. The prefix pass alone
        // misses a dropped interior letter — "record-only" for "records-only" —
        // which is the typo that actually happened, so the distance pass is not
        // a nicety.
        var suggestion = known.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase))
            ?? known.FirstOrDefault(k => k.StartsWith(name, StringComparison.OrdinalIgnoreCase) || name.StartsWith(k, StringComparison.OrdinalIgnoreCase))
            ?? known.Select(k => (k, d: EditDistance(k, name)))
                    .Where(x => x.d <= 2)
                    .OrderBy(x => x.d)
                    .Select(x => x.k)
                    .FirstOrDefault();

        return suggestion != null
            ? $"'{bad}' is not a serial. Flags take two dashes: --{suggestion}."
            : $"'{bad}' is not a serial. Flags take two dashes; run 'fleetmate wipe --help' for the list.";
    }

    /// <summary>The double-dash names a command declares, without the dashes.</summary>
    public static IEnumerable<string> LongOptionNames(Command command) =>
        command.Options
            .SelectMany(o => o.Aliases)
            .Where(a => a.StartsWith("--", StringComparison.Ordinal))
            .Select(a => a[2..]);

    /// <summary>Levenshtein distance, case-insensitive. It runs once per
    /// declared option against one short token, so the quadratic cost is
    /// irrelevant.</summary>
    private static int EditDistance(string a, string b)
    {
        a = a.ToLowerInvariant();
        b = b.ToLowerInvariant();
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    /// <summary>
    /// The serials to act on: those given, those in --file, and those the
    /// inventory holds for --location and --model. Null when the run must
    /// stop: on Ledgine, a location or model that matches nothing exactly or
    /// more than once, or a lookup that failed. Snipe-IT keeps its behaviour
    /// of reporting the miss and going on with the other targets.
    /// </summary>
    internal static async Task<List<string>?> ResolveTargetsAsync(
        string[] serials, string? location, string? model, string? file, IInventoryAssetSource? inventory)
    {
        var targets = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? serial)
        {
            var s = serial?.Trim();
            if (!string.IsNullOrEmpty(s) && seen.Add(s)) targets.Add(s);
        }

        foreach (var s in serials) Add(s);

        if (!string.IsNullOrEmpty(file))
        {
            if (!File.Exists(file))
                AnsiConsole.MarkupLine($"[red]Serial file not found: {Markup.Escape(file)}[/]");
            else
                foreach (var line in await File.ReadAllLinesAsync(file))
                {
                    var trimmed = line.Trim();
                    if (trimmed.Length > 0 && !trimmed.StartsWith('#')) Add(trimmed);
                }
        }

        if (!string.IsNullOrEmpty(location) || !string.IsNullOrEmpty(model))
        {
            if (inventory is not { IsConfigured: true })
            {
                var backend = inventory?.Backend.DisplayName() ?? "The inventory";
                AnsiConsole.MarkupLine($"[red]{backend} is not configured[/] — inventory targeting needs it. Run [cyan]fleetmate configure[/].");
                return targets;
            }

            var name = inventory.Backend.DisplayName();
            var strict = inventory.Backend == InventoryBackend.Ledgine;
            InventoryTargetLookup lookup;
            try
            {
                lookup = await inventory.TargetSerialsAsync(
                    string.IsNullOrEmpty(location) ? null : location,
                    string.IsNullOrEmpty(model) ? null : model);
            }
            catch (Exception ex)
            {
                AnsiConsole.MarkupLine($"[red]{name}: {Markup.Escape(InventoryAssetSources.Describe(ex, inventory.Backend))}[/]");
                Environment.ExitCode = 1;
                return strict ? null : targets;
            }

            if (strict && TargetLookupRefusal(lookup, name) is { } refusal)
            {
                foreach (var line in refusal) AnsiConsole.MarkupLine(line);
                return null;
            }

            switch (lookup)
            {
                case InventoryTargetLookup.NoLocation missing:
                    AnsiConsole.MarkupLine($"[red]No {name} location matches '{Markup.Escape(missing.Value)}'[/]");
                    return targets;
                case InventoryTargetLookup.NoModel missing:
                    AnsiConsole.MarkupLine($"[red]No {name} model matches '{Markup.Escape(missing.Value)}'[/]");
                    return targets;
                case InventoryTargetLookup.Serials found:
                    if (strict)
                    {
                        if (!string.IsNullOrEmpty(location))
                            AnsiConsole.MarkupLine($"Location: {Markup.Escape(found.LocationPath ?? location)} [dim](only devices recorded at exactly this location; {found.LeftOutChildLocations} in its child locations left out)[/]");
                        if (found.LeftOutRetired > 0)
                            AnsiConsole.MarkupLine($"[yellow]{found.LeftOutRetired} retired, stored, disposed or lost item(s) left out[/]");
                    }
                    // Assets with no serial cannot be matched to a device record; say so
                    // rather than quietly shrinking the batch.
                    if (found.SkippedWithoutSerial > 0)
                        AnsiConsole.MarkupLine($"[yellow]{found.SkippedWithoutSerial} asset(s) skipped — no serial recorded in {name}[/]");
                    foreach (var serial in found.Values) Add(serial);
                    break;
            }
        }

        return targets;
    }

    /// <summary>
    /// What to say when --location or --model took their targets from Snipe-IT,
    /// and whether the run stops. Null when they did not: serials given by hand
    /// or by file, and every Ledgine run, are untouched.
    ///
    /// Snipe-IT answers reads while it is read-only or no longer updated, so a
    /// device that moved rooms or changed model since still comes back under
    /// the old one, and one that arrived since is missing. Nothing in the
    /// answer says so, and the mistake here is a wiped machine.
    /// </summary>
    internal static (IReadOnlyList<string> Lines, bool Refused)? SnipeListCheck(
        InventoryBackend? backend, bool fromInventory, bool confirm, bool accepted)
    {
        if (!fromInventory || backend != InventoryBackend.Snipe) return null;
        var lines = new List<string>
        {
            "Warning: these targets were read from Snipe-IT. If Snipe-IT is read-only or no longer kept up to date, devices that moved since are listed in the wrong place and newer ones are missing.",
        };
        var refused = confirm && !accepted;
        if (refused)
            lines.Add("Nothing was changed. Read the list in a dry run, then add --accept-snipe-list to act on it, or give the serials themselves.");
        return (lines, refused);
    }

    /// <summary>
    /// The lines that stop a Ledgine-targeted wipe: what failed to match, then
    /// each candidate indented. Null when the lookup found its targets.
    /// </summary>
    internal static IReadOnlyList<string>? TargetLookupRefusal(InventoryTargetLookup lookup, string name)
    {
        var (headline, candidates) = lookup switch
        {
            InventoryTargetLookup.NoLocation x => ($"No {name} location exactly matches '{x.Value}'", x.Candidates),
            InventoryTargetLookup.AmbiguousLocation x => ($"'{x.Value}' matches more than one {name} location", x.Candidates),
            InventoryTargetLookup.NoModel x => ($"No {name} model exactly matches '{x.Value}'", x.Candidates),
            InventoryTargetLookup.AmbiguousModel x => ($"'{x.Value}' matches more than one {name} model", x.Candidates),
            _ => ((string?)null, (IReadOnlyList<string>)Array.Empty<string>()),
        };
        if (headline == null) return null;
        return new[] { $"[red]{Markup.Escape(headline)}[/]" }
            .Concat(candidates.Select(c => $"  {Markup.Escape(c)}"))
            .ToList();
    }

    private static void DisplayPlan(List<GraphService.DeviceRecordState> states, string mode, bool twinsOnly, bool recordsOnly)
    {
        AnsiConsole.MarkupLine(PlanSummary(states, mode, twinsOnly, recordsOnly));

        AnsiConsole.WriteLine();

        var table = new Table { Border = TableBorder.Rounded };
        table.AddColumn("Serial");
        table.AddColumn("Device");
        table.AddColumn("Intune");
        table.AddColumn("Entra");
        table.AddColumn("AutoPilot");
        table.AddColumn("Note");

        foreach (var s in states)
        {
            var note = s.IsOrphaned
                ? "[red]orphaned — Entra object with no Intune record[/]"
                : s.Intune == null && s.EntraDevices.Count == 0
                    ? "[dim]no directory records[/]"
                    : "";

            var twins = GraphService.StaleEntraTwins(s);
            if (twins.Count > 0)
                note = string.IsNullOrEmpty(note)
                    ? $"[yellow]{twins.Count} stale twin(s) will be deleted[/]"
                    : $"{note} [yellow]({twins.Count} stale twin(s))[/]";

            table.AddRow(
                Markup.Escape(s.Serial),
                Markup.Escape(s.Intune?.DeviceName ?? s.EntraDevices.FirstOrDefault()?.DisplayName ?? "-"),
                s.Intune == null ? "[yellow]none[/]" : "[green]present[/]",
                s.EntraDevices.Count == 0 ? "[yellow]none[/]" : $"[green]{s.EntraDevices.Count}[/]",
                s.Autopilot == null ? "[red]missing[/]" : "[green]present[/]",
                note);
        }

        AnsiConsole.Write(table);

        var noAutopilot = states.Count(s => s.Autopilot == null);
        if (noAutopilot > 0)
            AnsiConsole.MarkupLine($"[yellow]{noAutopilot} device(s) have no AutoPilot identity[/] — those will not find a deployment profile at OOBE.");
    }

    /// <summary>
    /// The plan line for a dry run. Split out from the display so the wording is
    /// testable: what this line says is the whole contract of a dry run, and it
    /// has to describe these devices rather than the flags in the abstract.
    /// </summary>
    internal static string PlanSummary(
        IReadOnlyList<GraphService.DeviceRecordState> states, string mode, bool twinsOnly, bool recordsOnly)
    {
        if (recordsOnly)
            return "[bold]Plan:[/] clean directory records only — no reset is sent.";

        var resettable = states.Count(s => s.Intune != null);

        if (resettable == 0)
            return "[bold]Plan:[/] [yellow]no reset can be sent[/] — no target has an Intune record. Stale Intune and Entra records will still be deleted.";

        var cleanup = twinsOnly
            ? "then delete stale Entra twins (the enrollment it returns to is kept)"
            : "then delete stale Intune and Entra records";
        return $"[bold]Plan:[/] {Markup.Escape(mode)} for {resettable} of {states.Count} device(s), {cleanup}. The AutoPilot identity is always kept.";
    }

    /// <summary>
    /// The closing line. A run that changed nothing must not report "Done" — that
    /// is what lets an operator walk away from a device still in the state they
    /// ran the command to fix.
    /// </summary>
    internal static string OutcomeSummary(int changed, int failures, int total)
    {
        if (failures > 0)
            return $"[red]{failures} failure(s)[/] across {total} device(s).";

        return changed == 0
            ? $"[yellow]Nothing to do.[/] No change was made to {total} device(s)."
            : $"[green]Done.[/] {changed} of {total} device(s) changed.";
    }
}
