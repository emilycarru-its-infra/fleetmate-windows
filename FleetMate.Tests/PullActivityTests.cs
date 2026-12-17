using FleetMate.Core.Models.Projects;
using Xunit;

namespace FleetMate.Tests;

/// <summary>Pull request activity: push notes hidden, the other system notes folded, a person's words left alone.</summary>
public class PullActivityTests
{
    private static readonly DateTime Day = new(2026, 1, 5, 9, 0, 0, DateTimeKind.Utc);

    private static PullRequestComment System(string body, string author = "demo-user", int minutes = 0, string? threadType = null) => new()
    {
        Id = Guid.NewGuid().ToString(),
        AuthorName = author,
        Body = body,
        Date = Day.AddMinutes(minutes),
        IsSystem = true,
        ThreadType = threadType,
    };

    private static PullRequestComment Person(string body, string author = "demo-author", int minutes = 0, string? threadType = null) => new()
    {
        Id = Guid.NewGuid().ToString(),
        AuthorName = author,
        Body = body,
        Date = Day.AddMinutes(minutes),
        IsSystem = false,
        ThreadType = threadType,
    };

    [Fact]
    public void PushNotes_AreHiddenByThreadTypeOrByTheirSentence()
    {
        var comments = new[]
        {
            System("The reference refs/heads/feature/demo was updated.", threadType: "RefUpdate"),
            System("Something else entirely", threadType: "refupdate"),
            System("<p>The reference <b>refs/heads/feature/demo</b> was updated.</p>"),
            System("demo-user approved the pull request"),
        };

        var entries = PullActivity.Entries(comments);
        Assert.Single(entries);
        Assert.Equal("demo-user approved the pull request", entries[0].Text);
    }

    [Fact]
    public void ARealPersonsComment_IsNeverHidden_EvenWhenItLooksLikeAPushNote()
    {
        var looksLikeAPush = Person("The reference refs/heads/main was updated.", threadType: "RefUpdate");

        Assert.False(PullActivity.IsPushNote(looksLikeAPush));
        Assert.Contains(looksLikeAPush, PullActivity.Conversation(new[] { looksLikeAPush }));
        Assert.Empty(PullActivity.Entries(new[] { looksLikeAPush }));
    }

    [Fact]
    public void RepeatedNotes_FoldToOneLineWithACount_NewestFirst()
    {
        var comments = new[]
        {
            System("demo-user voted 10", minutes: 1),
            System("demo-user changed the status to Active", author: "demo-user", minutes: 5),
            System("demo-user voted 10", minutes: 9),
            System("demo-user voted 10", minutes: 3),
        };

        var entries = PullActivity.Entries(comments);
        Assert.Equal(2, entries.Count);
        Assert.Equal("demo-user voted 10", entries[0].Text);
        Assert.Equal(3, entries[0].Count);
        Assert.Equal(Day.AddMinutes(9), entries[0].Date);
        Assert.Equal("demo-user voted 10 (×3)", entries[0].Label);
        Assert.Equal("demo-user changed the status to Active", entries[1].Label);
    }

    [Fact]
    public void ANoteThatDoesNotNameItsAuthor_IsLedByThem_AndOtherAuthorsAreNotFolded()
    {
        var entries = PullActivity.Entries(new[]
        {
            System("approved", author: "demo-one", minutes: 2),
            System("approved", author: "demo-two", minutes: 1),
        });

        Assert.Equal(new[] { "demo-one approved", "demo-two approved" }, entries.Select(e => e.Label));
    }

    [Fact]
    public void Detail_ConversationLeavesSystemNotesOut_AndCountsOnlyPeople()
    {
        var detail = new PullRequestDetail
        {
            Comments = { Person("Looks good."), System("demo-user voted 10"), System("The reference refs/heads/x was updated.", threadType: "RefUpdate") },
        };

        Assert.Single(detail.Conversation);
        Assert.Single(detail.Activity);
    }

    [Fact]
    public void PlainText_RemovesTagsAndCollapsesSpace()
    {
        Assert.Equal("a b", PullActivity.PlainText("<p>a   <i>b</i></p>\n"));
        Assert.Equal("", PullActivity.PlainText(null));
    }
}
