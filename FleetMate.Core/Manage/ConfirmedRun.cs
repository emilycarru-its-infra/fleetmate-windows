using FleetMate.Core.Models.Manage;

namespace FleetMate.Core.Manage;

/// <summary>One piece of the text a run sends. A hidden piece is a secret: it is sent, and shown as a mark.</summary>
public sealed record ScriptPart(string Text, bool Hidden = false);

/// <summary>A machine as it was shown for confirmation: its serial, name and the address from the last scan.</summary>
public sealed record ConfirmedTarget(string Serial, string Name, string Address);

/// <summary>
/// What an operator confirms and what then runs: one value. The text sent and
/// the text shown are both built from the same parts, and the machines are the
/// ones listed, so the confirmation cannot describe something other than the run.
/// </summary>
public sealed class ConfirmedRun
{
    /// <summary>What stands for a hidden value on screen.</summary>
    public const string HiddenMark = "••••••••";

    private readonly IReadOnlyList<ScriptPart> _parts;

    public string Label { get; }
    public CommandTrustLevel Trust { get; }
    /// <summary>True when the text came from a template with values filled in.</summary>
    public bool IsFilled { get; }
    /// <summary>What the history keeps: the text as typed or saved, never a filled-in value.</summary>
    public string HistoryCommand { get; }
    public IReadOnlyList<ConfirmedTarget> Targets { get; }

    private ConfirmedRun(string label, IReadOnlyList<ScriptPart> parts, string historyCommand, bool filled, CommandTrustLevel trust, IReadOnlyList<ConfirmedTarget> targets)
    {
        Label = label;
        _parts = parts;
        HistoryCommand = historyCommand;
        IsFilled = filled;
        Trust = trust;
        Targets = targets;
    }

    /// <summary>Text typed or taken from the library, sent as written.</summary>
    public static ConfirmedRun Typed(string label, string script, CommandTrustLevel trust, IReadOnlyList<ConfirmedTarget> targets) =>
        new(label, new[] { new ScriptPart(script) }, script, filled: false, trust, targets);

    /// <summary>A template with its values filled in; the history keeps <paramref name="template"/>.</summary>
    public static ConfirmedRun Filled(string label, IReadOnlyList<ScriptPart> parts, string template, CommandTrustLevel trust, IReadOnlyList<ConfirmedTarget> targets) =>
        new(label, parts, template, filled: true, trust, targets);

    public static IReadOnlyList<ConfirmedTarget> TargetsOf(IEnumerable<MachineRowViewModel> rows) =>
        rows.Select(r => new ConfirmedTarget(r.Serial, r.Name, r.Ip)).ToList();

    /// <summary>The text sent to every machine. For the runner only: it holds every value, secrets included.</summary>
    public string Script => string.Concat(_parts.Select(p => p.Text));

    /// <summary>The same text with hidden values replaced by the mark.</summary>
    public string DisplayScript => string.Concat(_parts.Select(p => p.Hidden ? HiddenMark : p.Text));

    public bool HasHiddenValue => _parts.Any(p => p.Hidden);

    /// <summary>Every line of the text as shown, with characters that could hide made visible.</summary>
    public IReadOnlyList<string> ScriptLines => ConfirmationDisplay.Lines(DisplayScript);

    /// <summary>One line per machine: name and address.</summary>
    public IReadOnlyList<string> TargetLines =>
        Targets.Select(t => ConfirmationDisplay.Line(t.Name) + "  " + ConfirmationDisplay.Line(t.Address)).ToList();

    public string Title => Trust.WarningTitle();

    public string Explanation => Trust == CommandTrustLevel.Safe ? "Check the command and the machines below before it runs." : Trust.WarningMessage();

    public string ScriptHeading
    {
        get
        {
            var lines = ScriptLines.Count;
            return $"The command: {lines} line{(lines == 1 ? "" : "s")}, {DisplayScript.Length} characters" + (HasHiddenValue ? $"; a hidden value shows as {HiddenMark}" : "");
        }
    }

    public string TargetsHeading => $"{ManageText.Machines(Targets.Count)}, addresses from the last scan";

    public string RunButton => $"Run on {ManageText.Machines(Targets.Count)}";

    /// <summary>A filled-in template always asks; other commands ask unless they are rated safe.</summary>
    public bool NeedsConfirmation => IsFilled || Trust != CommandTrustLevel.Safe;
}

/// <summary>How the confirmation shows text. A character that could hide something is written as an escape.</summary>
public static class ConfirmationDisplay
{
    /// <summary>What stands for a space that could hide text.</summary>
    public const string SpaceMark = "\u2423";

    /// <summary>
    /// One line as shown: a control, format, separator, private-use or unassigned
    /// character is written as <c>\u{XXXX}</c>, and a space at either end of the
    /// line or in a run of two or more is written as the space mark. A tab stays a tab.
    /// </summary>
    public static string Line(string text)
    {
        var chars = new List<string>();
        foreach (var rune in (text ?? "").EnumerateRunes())
        {
            var category = System.Text.Rune.GetUnicodeCategory(rune);
            var hidden = rune.Value != '\t' && category is System.Globalization.UnicodeCategory.Control
                or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.LineSeparator
                or System.Globalization.UnicodeCategory.ParagraphSeparator
                or System.Globalization.UnicodeCategory.PrivateUse
                or System.Globalization.UnicodeCategory.OtherNotAssigned
                or System.Globalization.UnicodeCategory.Surrogate;
            chars.Add(hidden ? "\\u{" + rune.Value.ToString("X") + "}" : rune.ToString());
        }
        var i = 0;
        while (i < chars.Count)
        {
            if (chars[i] != " ") { i++; continue; }
            var end = i;
            while (end < chars.Count && chars[end] == " ") end++;
            if (i == 0 || end == chars.Count || end - i >= 2)
                for (var p = i; p < end; p++) chars[p] = SpaceMark;
            i = end;
        }
        return string.Concat(chars);
    }

    /// <summary>Every line of a script, split on line feeds, so a carriage return stays visible at the end of its line.</summary>
    public static IReadOnlyList<string> Lines(string script) => script.Split('\n').Select(Line).ToList();
}

/// <summary>
/// The notification for a finished run, worded as on the Mac: the run's label and
/// the three counts. It never carries a machine name, an address or any output.
/// </summary>
public static class RunNotification
{
    private const int MaxLabel = 80;

    public static (string Title, string Body) Text(string label, int succeeded, int failed, int offline)
    {
        var clean = new string((label ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        if (clean.Length == 0) clean = "Command";
        if (clean.Length > MaxLabel) clean = clean[..(MaxLabel - 1)] + "\u2026";
        return ($"{clean} finished", $"{succeeded} succeeded, {failed} failed, {offline} offline");
    }
}
