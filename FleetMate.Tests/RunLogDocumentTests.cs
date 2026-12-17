using System.Diagnostics;
using Xunit;

namespace FleetMate.Tests;

/// <summary>A log read for display: colour codes and stamps off, groups, failures, find.</summary>
public class RunLogDocumentTests
{
    private const string Azure = """
        2026-11-03T14:00:01.0000000Z ##[section]Starting: Build
        2026-11-03T14:00:02.0000000Z ##[group]Run restore
        2026-11-03T14:00:02.5000000Z restoring
        2026-11-03T14:00:03.0000000Z ##[command]dotnet restore
        2026-11-03T14:00:04.0000000Z ##[endgroup]
        2026-11-03T14:00:05.0000000Z ##[warning]Package is old
        2026-11-03T14:00:06.0000000Z ##[group]Run tests
        2026-11-03T14:00:07.0000000Z ##[group]Inner
        2026-11-03T14:00:07.5000000Z ##[error]1 test failed
        2026-11-03T14:00:08.0000000Z ##[endgroup]
        2026-11-03T14:00:08.5000000Z after inner
        2026-11-03T14:00:09.0000000Z ##[endgroup]
        2026-11-03T14:00:10.0000000Z done
        """;

    [Fact]
    public void StampsAndMarkersComeOffAndKindsAreRecognised()
    {
        var log = RunLogDocument.Parse(Azure);

        Assert.Equal("Starting: Build", log.Lines[0].Text);
        Assert.Equal(RunLogKind.Section, log.Lines[0].Kind);
        Assert.Equal(RunLogKind.GroupHeader, log.Lines[1].Kind);
        Assert.Equal("Run restore", log.Lines[1].Text);
        Assert.Equal(RunLogKind.Command, log.Lines.Single(l => l.Text == "dotnet restore").Kind);
        Assert.Equal(RunLogKind.Warning, log.Lines.Single(l => l.Text == "Package is old").Kind);
        Assert.Equal(RunLogKind.Error, log.Lines.Single(l => l.Text == "1 test failed").Kind);
        Assert.DoesNotContain(log.Lines, l => l.Text.Contains("endgroup"));
        Assert.Equal(Azure, log.Raw);
    }

    [Fact]
    public void LinesKeepTheirNumberInTheRawLog()
    {
        var log = RunLogDocument.Parse(Azure);
        // The two endgroup lines are not drawn, but the numbers do not close the gap.
        Assert.Equal(13, log.Lines[^1].Number);
        Assert.Equal(11, log.Lines.Single(l => l.Text == "after inner").Number);
    }

    [Fact]
    public void CollapsingAGroupHidesItsLinesAndNoOthers()
    {
        var log = RunLogDocument.Parse(Azure);
        Assert.Equal(3, log.GroupCount);
        // A group header opened inside another ends it: groups do not nest.
        Assert.Equal(-1, log.Lines.Single(l => l.Text == "Inner").Group);

        var all = log.Visible(new HashSet<int>());
        Assert.Equal(log.Lines.Count, all.Count);

        var inner = log.Lines.Single(l => l.Text == "Inner").Opens!.Value;
        var texts = log.Visible(new HashSet<int> { inner }).Select(i => log.Lines[i].Text).ToList();
        Assert.Contains("Inner", texts);
        Assert.DoesNotContain("1 test failed", texts);
        Assert.Contains("restoring", texts);
        Assert.Contains("done", texts);
    }

    [Fact]
    public void GroupsStartCollapsedExceptWhereSomethingFailed()
    {
        var log = RunLogDocument.Parse(Azure);
        var closed = log.DefaultCollapsed();

        var restore = log.Lines.Single(l => l.Text == "Run restore").Opens!.Value;
        var tests = log.Lines.Single(l => l.Text == "Run tests").Opens!.Value;
        var inner = log.Lines.Single(l => l.Text == "Inner").Opens!.Value;
        Assert.Contains(restore, closed);
        Assert.Contains(tests, closed);
        Assert.DoesNotContain(inner, closed);
    }

    [Fact]
    public void AMatchInACollapsedGroupCanBeRevealed()
    {
        var log = RunLogDocument.Parse(Azure);
        var match = log.Find("restoring").Single();

        var needed = log.GroupsAround(match).ToList();

        Assert.Single(needed);
        Assert.Contains(match, log.Visible(new HashSet<int>()));
        Assert.DoesNotContain(match, log.Visible(needed.ToHashSet()));
    }

    [Fact]
    public void GitHubGroupsAndAnnotationsAreRecognised()
    {
        var log = RunLogDocument.Parse("::group::Setup\nline\n::endgroup::\n::error file=a.cs,line=3::It broke\n::warning::Careful\nError: oops\nplain\n");

        Assert.Equal("Setup", log.Lines[0].Text);
        Assert.Equal(RunLogKind.GroupHeader, log.Lines[0].Kind);
        Assert.Equal(0, log.Lines[1].Group);
        Assert.Equal("It broke", log.Lines[2].Text);
        Assert.Equal(RunLogKind.Error, log.Lines[2].Kind);
        Assert.Equal(-1, log.Lines[2].Group);
        Assert.Equal(RunLogKind.Warning, log.Lines[3].Kind);
        Assert.Equal(RunLogKind.Error, log.Lines[4].Kind);
        Assert.Equal(6, log.Lines.Count);
    }

    [Fact]
    public void AnsiColourCodesAndWindowsLineEndingsAreTakenOff()
    {
        var log = RunLogDocument.Parse("\u001b[31;1mred\u001b[0m text\r\nnext\r\n");

        Assert.Equal(new[] { "red text", "next" }, log.Lines.Select(l => l.Text));
    }

    [Fact]
    public void AnUnclosedGroupRunsToTheEnd()
    {
        var log = RunLogDocument.Parse("##[group]Open\ninside\nstill inside");
        Assert.All(log.Lines.Skip(1), l => Assert.Equal(0, l.Group));
        Assert.Single(log.Visible(new HashSet<int> { 0 }));
    }

    [Fact]
    public void EmptyAndMissingLogsAreEmpty()
    {
        Assert.Empty(RunLogDocument.Parse(null).Lines);
        Assert.Empty(RunLogDocument.Parse("").Lines);
        Assert.Single(RunLogDocument.Parse("\n").Lines);
    }

    [Fact]
    public void FindIgnoresCaseAndStepsRoundWithWrap()
    {
        var log = RunLogDocument.Parse("Alpha\nbeta\nALPHA again\ngamma");
        var matches = log.Find("alpha");

        Assert.Equal(new[] { 0, 2 }, matches);
        Assert.Empty(log.Find(""));
        Assert.Empty(log.Find(null));
        Assert.Empty(log.Find("zeta"));
        Assert.Equal(0, RunLogDocument.Step(matches, -1, true));
        Assert.Equal(1, RunLogDocument.Step(matches, -1, false));
        Assert.Equal(1, RunLogDocument.Step(matches, 0, true));
        Assert.Equal(0, RunLogDocument.Step(matches, 1, true));
        Assert.Equal(1, RunLogDocument.Step(matches, 0, false));
        Assert.Equal(-1, RunLogDocument.Step(Array.Empty<int>(), 0, true));
    }

    [Fact]
    public void AVeryLargeLogParsesQuicklyAndFindsInOnePass()
    {
        var text = string.Join("\n", Enumerable.Range(1, 200_000).Select(i =>
            i % 1000 == 0 ? $"2026-11-03T14:00:00.0000000Z ##[group]Group {i}" : $"2026-11-03T14:00:00.0000000Z line {i} \u001b[32mok\u001b[0m"));
        var timer = Stopwatch.StartNew();

        var log = RunLogDocument.Parse(text);
        var closed = log.DefaultCollapsed();
        var visible = log.Visible(closed);
        var found = log.Find("line 199999");

        timer.Stop();
        Assert.Equal(200_000, log.Lines.Count);
        Assert.Equal(200, log.GroupCount);
        // Every group header and the 999 lines before the first one.
        Assert.Equal(200 + 999, visible.Count);
        Assert.Single(found);
        Assert.True(timer.ElapsedMilliseconds < 5000, $"took {timer.ElapsedMilliseconds} ms");
    }
}
