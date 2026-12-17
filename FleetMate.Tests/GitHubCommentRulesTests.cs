using System.Text.Json;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;
using Xunit;

namespace FleetMate.Tests;

/// <summary>Who may edit or delete an issue comment, and how reactions move.</summary>
public class GitHubCommentRulesTests
{
    private static GitHubComment Comment(long userId, string login) => new() { Id = 1, User = new GitHubUser { Id = userId, Login = login } };

    [Fact]
    public void AccountIdDecidesOwnership()
    {
        var viewer = new GitHubViewer(42, "avery-quinn");
        Assert.True(GitHubCommentRules.IsOwn(Comment(42, "avery-quinn"), viewer));
        Assert.True(GitHubCommentRules.IsOwn(Comment(42, "renamed-since"), viewer));
        Assert.False(GitHubCommentRules.IsOwn(Comment(43, "avery-quinn"), viewer));
    }

    [Fact]
    public void WithoutIdsTheLoginDecidesAndCaseDoesNotMatter()
    {
        var viewer = new GitHubViewer(0, "Avery-Quinn");
        Assert.True(GitHubCommentRules.IsOwn(Comment(0, "avery-quinn"), viewer));
        Assert.False(GitHubCommentRules.IsOwn(Comment(0, "jordan-lee"), viewer));
    }

    [Fact]
    public void NobodyOwnsACommentWithoutAViewerOrAnAuthor()
    {
        Assert.False(GitHubCommentRules.IsOwn(Comment(1, "avery-quinn"), null));
        Assert.False(GitHubCommentRules.IsOwn(new GitHubComment(), new GitHubViewer(1, "avery-quinn")));
        Assert.False(GitHubCommentRules.IsOwn(Comment(0, ""), new GitHubViewer(0, "")));
    }

    [Fact]
    public void AddingAReactionCountsItOnceAndMarksItMine()
    {
        var list = GitHubCommentRules.Apply(new[] { new GitHubReaction("HEART", 2, false) }, "HEART", add: true);
        Assert.Equal(new GitHubReaction("HEART", 3, true), Assert.Single(list));
        Assert.Equal(list, GitHubCommentRules.Apply(list, "HEART", add: true));
    }

    [Fact]
    public void TakingBackTheLastReactionRemovesTheChip()
    {
        var list = GitHubCommentRules.Apply(new[] { new GitHubReaction("LAUGH", 1, true) }, "LAUGH", add: false);
        Assert.Empty(list);
        Assert.Empty(GitHubCommentRules.Apply(list, "LAUGH", add: false));
    }

    [Fact]
    public void ANewReactionJoinsTheList()
    {
        var list = GitHubCommentRules.Apply(new[] { new GitHubReaction("HEART", 2, false) }, "THUMBS_UP", add: true);
        Assert.Equal(new[] { "HEART", "THUMBS_UP" }, list.Select(r => r.Content));
    }

    [Fact]
    public void ReactionsParseByCommentAndSkipEmptyGroups()
    {
        using var document = JsonDocument.Parse("""
        { "repository": { "issue": { "comments": { "nodes": [
            { "id": "c1", "reactionGroups": [
                { "content": "THUMBS_UP", "viewerHasReacted": true, "users": { "totalCount": 2 } },
                { "content": "HEART", "viewerHasReacted": false, "users": { "totalCount": 0 } } ] },
            { "id": "c2", "reactionGroups": [] } ] } } } }
        """);
        var parsed = GitHubCommentRules.ParseReactions(document.RootElement);
        Assert.Equal(new GitHubReaction("THUMBS_UP", 2, true), Assert.Single(parsed["c1"]));
        Assert.Empty(parsed["c2"]);
    }

    [Fact]
    public void AnUnexpectedAnswerParsesAsNoReactions()
    {
        using var document = JsonDocument.Parse("""{ "repository": null }""");
        Assert.Empty(GitHubCommentRules.ParseReactions(document.RootElement));
    }

    [Fact]
    public void TheAddMenuOffersTheMacsFourAndEveryContentHasAWord()
    {
        Assert.Equal(new[] { "Like", "Heart", "Celebrate", "Laugh" }, GitHubCommentRules.Choices.Select(c => c.Title));
        Assert.Equal("Dislike", GitHubCommentRules.Title("THUMBS_DOWN"));
        Assert.Equal("MYSTERY", GitHubCommentRules.Title("MYSTERY"));
    }

    [Fact]
    public void ACommentKeepsItsReactionsOutOfTheJson()
    {
        var comment = JsonSerializer.Deserialize<GitHubComment>(
            """{ "id": 7, "node_id": "n7", "body": "hi", "reactions": { "total_count": 3, "+1": 3 } }""",
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(comment);
        Assert.Empty(comment!.Reactions);
    }
}
