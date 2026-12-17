using FleetMate.Core.Services.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// Unsent comment and reply text kept across a restart, per service, account
/// and ticket. Fixtures are synthetic and live in a temporary folder.
/// </summary>
public sealed class UnsentDraftStoreTests : IDisposable
{
    private static readonly Guid Ada = new("3c9e1a40-0000-0000-0000-000000000001");
    private static readonly Guid Grace = new("3c9e1a40-0000-0000-0000-000000000002");
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fleetmate-drafts-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private UnsentDraftStore For(Guid person, string url = "https://tickets.example.edu/TDNext") =>
        UnsentDraftStore.ForScope(url, person, _root);

    [Fact]
    public void ACommentComesBackFromANewStore()
    {
        For(Ada).SetComment(101, "Waiting on the part.");

        Assert.Equal("Waiting on the part.", For(Ada).Comment(101));
        Assert.Null(For(Ada).Comment(102));
    }

    [Fact]
    public void ADraftBelongsToTheAccountAndTheService()
    {
        For(Ada).SetComment(101, "Mine");

        Assert.Null(For(Grace).Comment(101));
        Assert.Null(For(Ada, "https://other.example.edu/TDNext").Comment(101));
    }

    [Fact]
    public void ABlankCommentDeletesTheFile()
    {
        var store = For(Ada);
        store.SetComment(101, "Draft");
        Assert.Single(Directory.GetFiles(_root, "*.json", SearchOption.AllDirectories));

        store.SetComment(101, "   ");

        Assert.Null(store.Comment(101));
        Assert.Empty(Directory.GetFiles(_root, "*.json", SearchOption.AllDirectories));
    }

    [Fact]
    public void RepliesAreKeptPerEntryAndDroppedWhenBlankOrMissing()
    {
        var store = For(Ada);
        store.SetReplies(101, new Dictionary<int, string> { [7] = "One", [8] = "Two" }, new[] { 7, 8, 9 });
        Assert.Equal("Two", For(Ada).Replies(101)[8]);

        store.SetReplies(101, new Dictionary<int, string> { [7] = "One" }, new[] { 7, 8, 9 });

        var left = For(Ada).Replies(101);
        Assert.Single(left);
        Assert.Equal("One", left[7]);
    }

    [Fact]
    public void ACommentAndRepliesShareOneFilePerTicketAndGoTogether()
    {
        var store = For(Ada);
        store.SetComment(101, "Comment");
        store.SetReplies(101, new Dictionary<int, string> { [7] = "Reply" }, new[] { 7 });
        Assert.Single(Directory.GetFiles(_root, "*.json", SearchOption.AllDirectories));

        store.SetComment(101, null);
        Assert.Equal("Reply", store.Replies(101)[7]);
        store.SetReplies(101, new Dictionary<int, string>(), new[] { 7 });

        Assert.Empty(Directory.GetFiles(_root, "*.json", SearchOption.AllDirectories));
    }

    [Fact]
    public void AnUnreadableFileIsNoDraft()
    {
        var store = For(Ada);
        store.SetComment(101, "Draft");
        File.WriteAllText(Directory.GetFiles(_root, "*.json", SearchOption.AllDirectories)[0], "{ not json");

        Assert.Null(store.Comment(101));
        Assert.Empty(store.Replies(101));
    }

    [Fact]
    public void AnUnconfirmedPersonHasNoStore() =>
        Assert.Throws<ArgumentException>(() => UnsentDraftStore.ForScope("https://tickets.example.edu/TDNext", Guid.Empty, _root));
}
