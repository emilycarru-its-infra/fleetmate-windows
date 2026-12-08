namespace FleetMate.Core.Navigation;

/// <summary>
/// The app-wide keys FleetMate for Mac has in its menus, mapped to Windows
/// conventions: Alt+Left/Right for Back and Forward, Ctrl+Tab for the next tab.
/// </summary>
public enum AppShortcut
{
    Back,
    Forward,
    NextTab,
    PreviousTab,
    ShowList,
    ShowBoard,
    ShowInbox,
    ToggleFilters,
    ClearFilters,
    Refresh,
    ZoomIn,
    ZoomOut,
    ActualSize,
    ActivityLog,
    Settings,
}

[Flags]
public enum ShortcutModifiers
{
    None = 0,
    Control = 1,
    Shift = 2,
    Alt = 4,
}

/// <summary>One key for a shortcut. <see cref="Key"/> is a toolkit-neutral name (see <see cref="AppShortcutTable"/>).</summary>
public readonly record struct ShortcutBinding(AppShortcut Shortcut, string Key, ShortcutModifiers Modifiers)
{
    /// <summary>How the key reads in a tooltip, for example "Ctrl+Shift+F".</summary>
    public string Display
    {
        get
        {
            var parts = new List<string>();
            if (Modifiers.HasFlag(ShortcutModifiers.Control)) parts.Add("Ctrl");
            if (Modifiers.HasFlag(ShortcutModifiers.Alt)) parts.Add("Alt");
            if (Modifiers.HasFlag(ShortcutModifiers.Shift)) parts.Add("Shift");
            parts.Add(Key switch { "Plus" => "+", "Minus" => "-", "Comma" => ",", "BrowserBack" => "Back", "BrowserForward" => "Forward", _ => Key });
            return string.Join("+", parts);
        }
    }
}

/// <summary>
/// The shortcut table, free of any UI toolkit so both windows read the same one.
/// Keys are named neutrally: letters and digits by themselves ("F", "1"; the
/// number pad counts as the digit row), "Left", "Right", "Tab", "PageUp",
/// "PageDown", "F5", "Plus", "Minus", "Comma", and the mouse's "BrowserBack"
/// and "BrowserForward".
/// </summary>
public static class AppShortcutTable
{
    private const ShortcutModifiers Ctrl = ShortcutModifiers.Control;
    private const ShortcutModifiers Shift = ShortcutModifiers.Shift;
    private const ShortcutModifiers Alt = ShortcutModifiers.Alt;
    private const ShortcutModifiers None = ShortcutModifiers.None;

    public static IReadOnlyList<ShortcutBinding> Bindings { get; } = new ShortcutBinding[]
    {
        new(AppShortcut.Back, "Left", Alt),
        new(AppShortcut.Back, "BrowserBack", None),
        new(AppShortcut.Forward, "Right", Alt),
        new(AppShortcut.Forward, "BrowserForward", None),
        new(AppShortcut.NextTab, "Tab", Ctrl),
        new(AppShortcut.NextTab, "PageDown", Ctrl),
        new(AppShortcut.PreviousTab, "Tab", Ctrl | Shift),
        new(AppShortcut.PreviousTab, "PageUp", Ctrl),
        new(AppShortcut.ShowList, "1", Ctrl | Alt),
        new(AppShortcut.ShowBoard, "2", Ctrl | Alt),
        new(AppShortcut.ShowInbox, "3", Ctrl | Alt),
        new(AppShortcut.ToggleFilters, "F", Ctrl | Shift),
        new(AppShortcut.ClearFilters, "K", Ctrl | Shift),
        new(AppShortcut.Refresh, "F5", None),
        new(AppShortcut.Refresh, "R", Ctrl),
        new(AppShortcut.ZoomIn, "Plus", Ctrl),
        new(AppShortcut.ZoomIn, "Plus", Ctrl | Shift),
        new(AppShortcut.ZoomOut, "Minus", Ctrl),
        new(AppShortcut.ActualSize, "0", Ctrl),
        // Not Ctrl+Alt+L: other apps commonly take that as a global hotkey,
        // and a global hotkey reaches them before the window sees it.
        new(AppShortcut.ActivityLog, "L", Ctrl | Shift),
        new(AppShortcut.Settings, "Comma", Ctrl),
    };

    /// <summary>The shortcut for a neutral key name and modifiers, or null.</summary>
    public static AppShortcut? Resolve(string key, ShortcutModifiers modifiers)
    {
        foreach (var binding in Bindings)
            if (binding.Modifiers == modifiers && string.Equals(binding.Key, key, StringComparison.Ordinal))
                return binding.Shortcut;
        return null;
    }

    /// <summary>The first key for <paramref name="shortcut"/> that a person types, as a tooltip shows it.</summary>
    public static string Display(AppShortcut shortcut) =>
        Bindings.First(b => b.Shortcut == shortcut && b.Key is not ("BrowserBack" or "BrowserForward")).Display;
}
