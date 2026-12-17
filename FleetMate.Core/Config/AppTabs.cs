namespace FleetMate.Core.Config;

/// <summary>
/// The top-level tabs every window shows, shared by the WPF and WinUI apps and
/// kept in step with FleetMate for Mac (<c>AppTab</c>): declaration order is
/// display order and the Ctrl+1…Ctrl+9 order, Development leads and is the
/// launch tab, and Tickets goes last. An edition may fix its own tabs, in its
/// own order (TicketsMate carries Tickets alone); those may include
/// placeholders, which are not modules (<see cref="EditionTab"/>).
/// </summary>
public static class AppTabs
{
    /// <summary>Every module's tab, in tab-bar order.</summary>
    public static IReadOnlyList<string> Order { get; } = AppModules.Tabs.Select(m => m.Tag).ToList();

    /// <summary>
    /// The tabs showing for <paramref name="edition"/> once <paramref name="hidden"/>
    /// modules are left out. An edition that fixes its tabs shows all of them,
    /// in its own order.
    /// </summary>
    public static IReadOnlyList<string> Visible(AppEdition edition, IReadOnlySet<string> hidden) =>
        edition.Tabs ?? AppModules.Visible(Order, hidden);

    /// <summary>Where the app opens: the edition's launch tab.</summary>
    public static string LaunchTab(AppEdition edition) => edition.LaunchTab;

    /// <summary>
    /// The tab <paramref name="visible"/> opens on, the launch tab when it is
    /// showing and otherwise the first that is.
    /// </summary>
    public static string? StartTab(AppEdition edition, IReadOnlyList<string> visible) =>
        visible.Contains(LaunchTab(edition)) ? LaunchTab(edition) : visible.FirstOrDefault();

    /// <summary>The tab Ctrl+<paramref name="number"/> opens among the visible ones, or null.</summary>
    public static string? ForShortcut(IReadOnlyList<string> visible, int number) =>
        number is >= 1 and <= 9 && number <= visible.Count ? visible[number - 1] : null;

    /// <summary>The Segoe Fluent Icons glyph for a module's tab.</summary>
    public static string Glyph(string tag) =>
        AppModules.Tabs.FirstOrDefault(m => m.Tag == tag)?.Glyph ?? "";

    /// <summary>
    /// Tab <paramref name="tag"/> as <paramref name="edition"/> shows it: the
    /// edition's own definition when it fixes its tabs, otherwise the module's.
    /// </summary>
    public static EditionTab Describe(AppEdition edition, string tag) =>
        edition.TabFor(tag) ?? EditionTab.Module(tag);

    /// <summary>The tab of <paramref name="edition"/> whose link name is <paramref name="slug"/>, or null.</summary>
    public static EditionTab? ForSlug(AppEdition edition, string slug) =>
        (edition.TabList ?? AppModules.Tabs.Select(m => EditionTab.Module(m.Tag)).ToList())
            .FirstOrDefault(t => t.Slug.Equals(slug, StringComparison.OrdinalIgnoreCase));
}
