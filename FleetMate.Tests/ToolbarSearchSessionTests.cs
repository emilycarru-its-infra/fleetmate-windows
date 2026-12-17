using FleetMate.Core.Shared;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// The toolbar search field across tabs: each tab keeps its own filter, the
/// chip and Ctrl+K carry the typed text between scopes, and a page that
/// types into its filter brings the field back to tab scope.
/// </summary>
public class ToolbarSearchSessionTests
{
    [Fact]
    public void A_tab_with_a_list_opens_filtering_it()
    {
        var session = new ToolbarSearchSession();
        session.ShowTab("Devices");
        Assert.Equal(ToolbarSearchMode.Tab, session.Mode);
        Assert.True(session.ShowsChip);
        Assert.Equal("Devices", session.ChipLabel);
        Assert.Equal("Search devices", session.Placeholder);
    }

    [Theory]
    [InlineData("Knowledge")]
    [InlineData("Settings")]
    public void A_tab_with_no_list_only_searches_everything_and_shows_no_chip(string tab)
    {
        var session = new ToolbarSearchSession();
        session.ShowTab(tab);
        session.Find();
        Assert.Equal(ToolbarSearchMode.All, session.Mode);
        Assert.False(session.ShowsChip);
        Assert.Equal("Search everything", session.Placeholder);
    }

    [Fact]
    public void Typing_in_tab_scope_filters_the_tab_and_searches_nothing()
    {
        var session = new ToolbarSearchSession();
        session.ShowTab("Inventory");
        session.Type("DEMO-0042");
        Assert.Equal("DEMO-0042", session.TabFilter);
        Assert.Equal("", session.Query);
        Assert.Equal("DEMO-0042", session.Text);
    }

    [Fact]
    public void Searching_everything_carries_the_text_and_unfilters_the_tab()
    {
        var session = new ToolbarSearchSession();
        session.ShowTab("Devices");
        session.Type("DEMO-01");
        session.SearchEverything();
        Assert.Equal(ToolbarSearchMode.All, session.Mode);
        Assert.Equal("DEMO-01", session.Query);
        Assert.Equal("", session.TabFilter);
        Assert.Equal("All", session.ChipLabel);
        Assert.Equal("Search everything", session.Placeholder);
    }

    [Fact]
    public void The_chip_switches_back_carrying_the_text_into_the_filter()
    {
        var session = new ToolbarSearchSession();
        session.ShowTab("Tickets");
        session.SearchEverything();
        session.Type("printer");
        session.ToggleScope();
        Assert.Equal(ToolbarSearchMode.Tab, session.Mode);
        Assert.Equal("printer", session.TabFilter);
        Assert.Equal("", session.Query);
    }

    [Fact]
    public void Each_tab_remembers_its_own_filter()
    {
        var session = new ToolbarSearchSession();
        session.ShowTab("Devices");
        session.Type("DEMO-01");
        session.ShowTab("Inventory");
        Assert.Equal("", session.TabFilter);
        session.Type("DEMO-ASSET");
        session.ShowTab("Devices");
        Assert.Equal("DEMO-01", session.TabFilter);
        session.ShowTab("Inventory");
        Assert.Equal("DEMO-ASSET", session.TabFilter);
    }

    [Fact]
    public void Opening_a_tab_ends_a_search_of_everything()
    {
        var session = new ToolbarSearchSession();
        session.ShowTab("Devices");
        session.SearchEverything();
        session.Type("DEMO");
        session.ShowTab("Projects");
        Assert.Equal(ToolbarSearchMode.Tab, session.Mode);
        Assert.Equal("", session.Text);
        session.SearchEverything();
        Assert.Equal("", session.Query);
    }

    [Fact]
    public void Clear_empties_only_the_scope_showing()
    {
        var session = new ToolbarSearchSession();
        session.ShowTab("Devices");
        session.Type("DEMO-01");
        session.Clear();
        Assert.Equal("", session.Text);
        session.SearchEverything();
        session.Type("anything");
        session.Clear();
        Assert.Equal("", session.Query);
    }

    [Fact]
    public void A_page_typing_into_its_filter_brings_the_field_to_tab_scope()
    {
        var session = new ToolbarSearchSession();
        session.ShowTab("Development");
        session.SearchEverything();
        session.Type("half typed");
        session.SetTabFilter("DEMO Author");
        Assert.Equal(ToolbarSearchMode.Tab, session.Mode);
        Assert.Equal("DEMO Author", session.TabFilter);
        Assert.Equal("", session.Query);
    }

    [Fact]
    public void Find_and_search_everything_switch_scope_without_the_chip_in_a_single_module_edition()
    {
        var session = new ToolbarSearchSession(singleModule: true);
        session.ShowTab("Tickets");
        Assert.False(session.ShowsChip);
        Assert.Equal("Search tickets", session.AccessibleName);
        session.SearchEverything();
        Assert.Equal("Search all tickets", session.Placeholder);
        session.Find();
        Assert.Equal(ToolbarSearchMode.Tab, session.Mode);
        Assert.Equal("Search tickets or requestor", session.Placeholder);
    }

    [Theory]
    [InlineData(ToolbarSearchMode.Tab, "Ctrl+F")]
    [InlineData(ToolbarSearchMode.All, "Ctrl+K")]
    public void The_key_hint_names_the_key_for_the_scope(ToolbarSearchMode mode, string expected) =>
        Assert.Equal(expected, ToolbarSearchScopes.KeyHint(mode));

    [Fact]
    public void Every_tab_that_filters_has_a_prompt()
    {
        foreach (var tab in new[] { "Development", "Projects", "Devices", "Reporting", "Manage", "Inventory", "Identity", "Teams", "Tickets" })
            Assert.True(ToolbarSearchScopes.HasTabFilter(tab), tab);
        Assert.False(ToolbarSearchScopes.HasTabFilter(null));
    }
}
