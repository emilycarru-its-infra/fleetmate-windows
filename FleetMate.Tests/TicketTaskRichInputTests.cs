using FleetMate.Core.Models.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>The task editor's rich description: edited HTML is sent, an untouched one keeps its original exactly.</summary>
public class TicketTaskRichInputTests
{
    private static readonly TicketTaskWrite Original = new() { Title = "DEMO task", Description = "<p>Check <b>cables</b></p>" };

    private static TicketTaskWrite Read(TicketTaskForm form) =>
        TicketTaskInput.ReadForm(form with { Title = "DEMO task", EstimateText = "0" }, Original, 7).Values!;

    [Fact]
    public void AnUntouchedDescriptionKeepsItsOriginalHtml() =>
        Assert.Equal(Original.Description, Read(new TicketTaskForm { Description = TicketTaskFormat.PlainText(Original.Description) }).Description);

    [Fact]
    public void AnEditedDescriptionSendsTheEditorsHtml() =>
        Assert.Equal("<p>Replace the <em>cables</em></p>",
            Read(new TicketTaskForm { DescriptionHtml = "<p>Replace the <em>cables</em></p>" }).Description);

    [Fact]
    public void AnEmptiedDescriptionIsCleared() =>
        Assert.Null(Read(new TicketTaskForm { DescriptionHtml = "<p></p>" }).Description);
}
