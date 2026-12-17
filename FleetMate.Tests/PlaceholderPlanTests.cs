using FleetMate.Core.Manage;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// How a value goes into a saved command: always as a PowerShell single-quoted
/// literal, never as code, and a template that cannot be read safely is refused.
/// </summary>
public class PlaceholderPlanTests
{
    private static PlaceholderPlan Parse(string template)
    {
        Assert.True(PlaceholderPlan.TryParse(template, out var plan, out var refusal), refusal);
        return plan;
    }

    private static string? Refused(string template) =>
        PlaceholderPlan.TryParse(template, out _, out var refusal) ? null : refusal;

    private static string Fill(string template, string value, string name = "<NAME>")
    {
        var plan = Parse(template);
        Assert.True(plan.TryFill(new Dictionary<string, string> { [name] = value }, out var parts, out var refusal), refusal);
        return string.Concat(parts.Select(p => p.Text));
    }

    [Theory]
    [InlineData("jdoe", "Get-LocalUser -Name 'jdoe'")]
    [InlineData("it's", "Get-LocalUser -Name 'it''s'")]
    [InlineData("'; Remove-Item x; '", "Get-LocalUser -Name '''; Remove-Item x; '''")]
    [InlineData("$(Remove-Item x)", "Get-LocalUser -Name '$(Remove-Item x)'")]
    [InlineData("`$(whoami)`", "Get-LocalUser -Name '`$(whoami)`'")]
    [InlineData("a\"b $env:USERNAME ${x}", "Get-LocalUser -Name 'a\"b $env:USERNAME ${x}'")]
    [InlineData("a; b | c & d", "Get-LocalUser -Name 'a; b | c & d'")]
    [InlineData("<#x#> # y", "Get-LocalUser -Name '<#x#> # y'")]
    public void AValueIsAlwaysAQuotedLiteral(string value, string expected) =>
        Assert.Equal(expected, Fill("Get-LocalUser -Name <NAME>", value));

    [Theory]
    [InlineData("\u2018")]
    [InlineData("\u2019")]
    [InlineData("\u201A")]
    [InlineData("\u201B")]
    public void TypographicSingleQuotesAreDoubledToo(string quote)
    {
        var filled = Fill("Write-Output <NAME>", "x" + quote + "; Remove-Item y; " + quote);
        Assert.Equal("Write-Output 'x" + quote + quote + "; Remove-Item y; " + quote + quote + "'", filled);
        Assert.Equal("x" + quote + "; Remove-Item y; " + quote, PlaceholderPlan.Unquote(filled["Write-Output ".Length..]));
    }

    [Fact]
    public void TypographicDoubleQuotesStayInsideTheLiteral() =>
        Assert.Equal("Write-Output '\u201Cx\u201D \"y\"'", Fill("Write-Output <NAME>", "\u201Cx\u201D \"y\""));

    [Theory]
    [InlineData("a\nb")]
    [InlineData("a\rb")]
    [InlineData("a\r\nb")]
    [InlineData("a\u2028b")]
    [InlineData("a\u2029b")]
    [InlineData("a\u0085b")]
    [InlineData("a\0b")]
    [InlineData("a\tb")]
    [InlineData("a\u001Bb")]
    [InlineData("a\u200Bb")]
    [InlineData("a\u202Eb")]
    [InlineData("   ")]
    [InlineData("")]
    public void ALineBreakOrControlCharacterIsRefused(string value)
    {
        var plan = Parse("Write-Output <NAME>");
        Assert.False(plan.TryFill(new Dictionary<string, string> { ["<NAME>"] = value }, out _, out var refusal));
        Assert.NotNull(refusal);
        if (value.Trim().Length > 0) Assert.DoesNotContain(value.Trim(), refusal);
    }

    [Fact]
    public void ATooLongValueIsRefused()
    {
        var plan = Parse("Write-Output <NAME>");
        Assert.False(plan.TryFill(new Dictionary<string, string> { ["<NAME>"] = new string('a', PlaceholderPlan.MaxValueLength + 1) }, out _, out _));
        Assert.True(plan.TryFill(new Dictionary<string, string> { ["<NAME>"] = new string('a', PlaceholderPlan.MaxValueLength) }, out _, out _));
    }

    [Theory]
    [InlineData("Write-Output <NAME>")]
    [InlineData("Write-Output '<NAME>'")]
    [InlineData("Write-Output \"<NAME>\"")]
    [InlineData("Write-Output (<NAME>)")]
    [InlineData("Get-Thing -A <NAME>; Get-Thing -B <NAME>")]
    [InlineData("$n = <NAME>; Write-Output $n")]
    [InlineData("Get-Thing -Filter @{ Name = <NAME> }")]
    public void APlaceholderThatIsTheWholeArgumentIsAccepted(string template)
    {
        var plan = Parse(template);
        Assert.Equal(new[] { "<NAME>" }, plan.Placeholders);
        Assert.True(plan.TryFill(new Dictionary<string, string> { ["<NAME>"] = "x y" }, out var parts, out _));
        var text = string.Concat(parts.Select(p => p.Text));
        Assert.DoesNotContain("<NAME>", text);
        Assert.Contains("'x y'", text);
    }

    [Fact]
    public void AQuotedWholeArgumentLosesItsAuthorQuotes() =>
        Assert.Equal("Write-Output 'a''b'", Fill("Write-Output \"<NAME>\"", "a'b"));

    [Theory]
    [InlineData("Write-Output 'Hello <NAME>'", "inside a quoted string")]
    [InlineData("Write-Output \"Hello <NAME>\"", "double-quoted string")]
    [InlineData("Write-Output \"Hello $(<NAME>)\"", "quoted string")]
    [InlineData("Write-Output \"a $(Get-Date -f 'x <NAME>')\"", "quoted string")]
    [InlineData("Get-Thing -Filter \"Name='<NAME>'\"", "quoted string")]
    [InlineData("Write-Output @'\nhello <NAME>\n'@", "here-string")]
    [InlineData("Write-Output @\"\nhello <NAME>\n\"@", "here-string")]
    [InlineData("Get-Thing | Where-Object { $_.Name -eq <NAME> }", "script block")]
    [InlineData("Get-Thing | ForEach-Object { '<NAME>' }", "script block")]
    [InlineData("if ($x) { Write-Output <NAME> }", "script block")]
    [InlineData("Invoke-Command -ScriptBlock { Write-Output <NAME> }", "script block")]
    [InlineData("Write-Output ok # for <NAME>", "comment")]
    [InlineData("Write-Output ok <# <NAME> #>", "comment")]
    [InlineData("Write-Output prefix<NAME>", "joined")]
    [InlineData("Write-Output <NAME>suffix", "joined")]
    [InlineData("Write-Output -Name:<NAME>.Length", "joined")]
    [InlineData("Write-Output 'unclosed <NAME>", "never closed")]
    [InlineData("Write-Output `<NAME>", "could not be matched")]
    [InlineData("Write-Output ${a<NAME>}", "braced variable")]
    public void APlaceholderInAnUnsafePlaceIsRefusedWholly(string template, string reason)
    {
        var refusal = Refused(template);
        Assert.NotNull(refusal);
        Assert.Contains(reason, refusal);
        Assert.DoesNotContain("<NAME>", refusal);
    }

    [Fact]
    public void ATemplateWithoutPlaceholdersReadsWithNothingToFill()
    {
        var plan = Parse("Get-Service sshd | Where-Object { $_.Status -eq 'Running' }");
        Assert.False(plan.HasPlaceholders);
        Assert.Empty(plan.Placeholders);
        Assert.True(plan.TryFill(new Dictionary<string, string>(), out var parts, out _));
        Assert.Equal("Get-Service sshd | Where-Object { $_.Status -eq 'Running' }", string.Concat(parts.Select(p => p.Text)));
    }

    [Fact]
    public void ALiteralAfterAHashtableOrACommentOnAnotherLineIsStillRead()
    {
        var plan = Parse("# note\n$h = @{ a = 1 }\nWrite-Output <NAME>");
        Assert.True(plan.TryFill(new Dictionary<string, string> { ["<NAME>"] = "x" }, out var parts, out _));
        Assert.EndsWith("Write-Output 'x'", string.Concat(parts.Select(p => p.Text)));
    }

    [Fact]
    public void TheSameValueIsUsedAtEveryPlace()
    {
        Assert.Equal("Add -Member 'a''b'; Remove -Member 'a''b'", Fill("Add -Member <NAME>; Remove -Member <NAME>", "a'b"));
    }

    [Fact]
    public void AHiddenValueIsSentButMarkedAndPreviewedAsTheMark()
    {
        var plan = Parse("net user <USERNAME> <PASSWORD> /add");
        var values = new Dictionary<string, string> { ["<USERNAME>"] = "jdoe", ["<PASSWORD>"] = "hunter2" };

        Assert.True(plan.HasHidden);
        Assert.True(plan.TryFill(values, out var parts, out _));
        Assert.Equal("net user 'jdoe' 'hunter2' /add", string.Concat(parts.Select(p => p.Text)));
        Assert.Equal(new[] { false, true }, parts.Where(p => p.Text.StartsWith('\'')).Select(p => p.Hidden));

        var preview = plan.Preview(values);
        Assert.Equal("net user 'jdoe' " + ConfirmedRun.HiddenMark + " /add", preview);
        Assert.DoesNotContain("hunter2", preview);
    }

    [Fact]
    public void ThePreviewLeavesAnUnusableValueAsThePlaceholder()
    {
        var plan = Parse("Write-Output <A> <B>");
        Assert.Equal("Write-Output 'x' <B>", plan.Preview(new Dictionary<string, string> { ["<A>"] = "x", ["<B>"] = "a\nb" }));
        Assert.Equal("Write-Output <A> <B>", plan.Preview(new Dictionary<string, string>()));
    }

    [Fact]
    public void AFilledCommandIsOneConfirmedValueWhoseDisplayHidesOnlyTheSecret()
    {
        var plan = Parse("net user <USERNAME> <PASSWORD> /add");
        Assert.True(plan.TryFill(new Dictionary<string, string> { ["<USERNAME>"] = "jdoe", ["<PASSWORD>"] = "p'w" }, out var parts, out _));
        var run = ConfirmedRun.Filled("Create user", parts, "net user <USERNAME> <PASSWORD> /add", FleetMate.Core.Models.Manage.CommandTrustLevel.Caution, Array.Empty<ConfirmedTarget>());

        Assert.Equal("net user 'jdoe' 'p''w' /add", run.Script);
        Assert.Equal("net user 'jdoe' " + ConfirmedRun.HiddenMark + " /add", run.DisplayScript);
        Assert.Equal("net user <USERNAME> <PASSWORD> /add", run.HistoryCommand);
    }

    [Fact]
    public void EveryBundledCommandWithPlaceholdersCanTakeValues()
    {
        var unreadable = new List<string>();
        foreach (var category in FleetMate.Core.Services.Manage.CommandLibrary.LoadBundled())
            foreach (var command in category.Commands)
                if (PlaceholderPlan.TryParse(command.Command, out _, out var refusal) == false)
                    unreadable.Add(command.Label + ": " + refusal);
        Assert.True(unreadable.Count == 0, string.Join("\n", unreadable));
    }
}
