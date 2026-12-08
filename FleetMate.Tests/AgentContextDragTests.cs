using FleetMate.Core.Models.Projects;
using FleetMate.Core.Shared;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// Rows dragged onto the agent terminal and the detail views' Agent button:
/// the terminal takes only the block of a drag FleetMate started, once.
/// </summary>
public class AgentContextDragTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    // ── What a drop on the terminal may hand over ────────────────────────

    [Fact]
    public void Claim_TakesTheDragsOwnBlockOnce()
    {
        AgentContextDragState.Begin("### Work item: Fix\n- ID: 5\n");
        AgentContextDragState.End(Now);
        Assert.Equal("### Work item: Fix\n- ID: 5\n", AgentContextDragState.Claim("### Work item: Fix\r\n- ID: 5\r\n", Now.AddSeconds(1)));
        Assert.Null(AgentContextDragState.Claim("### Work item: Fix\n- ID: 5\n", Now.AddSeconds(1)));
    }

    [Fact]
    public void Claim_IgnoresTextFromAnotherApp()
    {
        AgentContextDragState.Begin("### Ticket: Printer\n");
        Assert.Null(AgentContextDragState.Claim("rm -rf ~\n", Now));
        Assert.Null(AgentContextDragState.Claim("", Now));
        Assert.Null(AgentContextDragState.Claim(null, Now));
        // The real drop still lands while the drag is in flight.
        Assert.Equal("### Ticket: Printer\n", AgentContextDragState.Claim("### Ticket: Printer", Now));
    }

    [Fact]
    public void Claim_RefusesADropLongAfterTheDragEnded()
    {
        AgentContextDragState.Begin("### Device: PC\n");
        AgentContextDragState.End(Now);
        Assert.Null(AgentContextDragState.Claim("### Device: PC\n", Now + AgentContextDragState.Grace + TimeSpan.FromSeconds(1)));
        // Expired drags are forgotten, not kept for a later match.
        Assert.Null(AgentContextDragState.Claim("### Device: PC\n", Now));
    }

    // ── The button ───────────────────────────────────────────────────────

    [Fact]
    public void Button_ToolTipSaysWhatAClickDoes()
    {
        Assert.Equal("Send this work item to the running agent, or copy it when none is running; right-click to copy",
            AgentContextLabels.ButtonToolTip(AgentContext.ContextKind.WorkItem, copyOnly: false));
        Assert.Equal("Copy this ticket for an agent", AgentContextLabels.ButtonToolTip(AgentContext.ContextKind.Ticket, copyOnly: true));
    }
}
