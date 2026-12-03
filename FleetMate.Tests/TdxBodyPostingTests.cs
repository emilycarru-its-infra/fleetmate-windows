using FleetMate.Core.Models.Tickets;
using Xunit;

namespace FleetMate.Tests;

public class TdxBodyPostingTests
{
    [Fact]
    public void RepliesAndDescriptionsCarryTheHtmlAsItIs()
    {
        Assert.Equal("<p>Hi</p>", TdxFeedReplyRequest.FromHtml("<p>Hi</p>").Body);
        var change = TicketDetailFields.DescriptionHtmlChange("<p>New</p>")!;
        Assert.Equal("<p>New</p>", change["Description"]);
        Assert.Equal(true, change["IsRichHtml"]);
        Assert.Null(TicketDetailFields.DescriptionHtmlChange(null));
    }

    [Fact]
    public void APlainReplyIsStillEscapedAndAnHtmlOneIsNot()
    {
        Assert.Equal("a &lt;b&gt;<br />c", TdxFeedReplyRequest.FromPlainText("a <b>\nc").Body);
        Assert.Equal("<p>a</p>", TdxFeedReplyRequest.FromHtml("<p>a</p>").Body);
    }

    [Fact]
    public void ANewTicketSendsTheModelsHtmlForARichDraftAndParagraphsForPlainText()
    {
        var draft = NewTicketDraft.For(null);
        draft.Description = TdxComposerBody.Marker + "<p>Hi <strong>there</strong></p><p></p><script>x()</script>";
        var request = draft.ToRequest();
        Assert.Equal("<p>Hi <strong>there</strong></p>", request.Description);
        Assert.True(request.IsRichHtml);

        draft.Description = "a <b>\nc";
        Assert.Equal("<p>a &lt;b&gt;</p><p>c</p>", draft.ToRequest().Description);

        draft.Description = TdxComposerBody.Marker + "<p></p>";
        Assert.Null(draft.ToRequest().Description);
        Assert.Null(draft.ToRequest().IsRichHtml);
    }

    [Fact]
    public void ATaskActivityEntryKeepsItsHtmlForTheFormattedView()
    {
        var entry = new TdxFeedEntry { Body = "<p>Swapped the <strong>cable</strong></p>", CreatedFullName = "Sam Example" };
        var item = TaskFeedItem.From(entry);
        Assert.Equal("<p>Swapped the <strong>cable</strong></p>", item.Html);
        Assert.Equal("Swapped the cable", item.Body);
        Assert.Equal("", TaskFeedItem.From(new TdxFeedEntry()).Html);
    }
}
