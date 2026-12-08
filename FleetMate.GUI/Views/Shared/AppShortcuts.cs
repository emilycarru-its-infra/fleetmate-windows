using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using FleetMate.Core.Navigation;

namespace FleetMate.GUI.Views.Shared;

internal static class AppShortcuts
{
    /// <summary>
    /// The shortcut for a key and modifiers, or null. <paramref name="key"/> is
    /// the real key: for Alt combinations WPF reports Key.System, so pass SystemKey.
    /// The table itself is <see cref="AppShortcutTable"/>, shared with the WinUI app.
    /// </summary>
    internal static AppShortcut? Resolve(Key key, ModifierKeys mods)
    {
        var name = key switch
        {
            >= Key.D0 and <= Key.D9 => (key - Key.D0).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => (key - Key.NumPad0).ToString(),
            Key.OemPlus or Key.Add => "Plus",
            Key.OemMinus or Key.Subtract => "Minus",
            Key.OemComma => "Comma",
            // Next and Prior are the same values as PageDown and PageUp, and ToString may name either.
            Key.PageDown => "PageDown",
            Key.PageUp => "PageUp",
            _ => key.ToString(),
        };
        var modifiers = ShortcutModifiers.None;
        if (mods.HasFlag(ModifierKeys.Control)) modifiers |= ShortcutModifiers.Control;
        if (mods.HasFlag(ModifierKeys.Shift)) modifiers |= ShortcutModifiers.Shift;
        if (mods.HasFlag(ModifierKeys.Alt)) modifiers |= ShortcutModifiers.Alt;
        if (mods.HasFlag(ModifierKeys.Windows)) return null;
        return AppShortcutTable.Resolve(name, modifiers);
    }
}

/// <summary>
/// A page that handles shortcuts itself. Pages that don't are reached by
/// their control names instead; see <see cref="PageCommands"/>.
/// </summary>
internal interface IPageCommands
{
    /// <summary>True when the page acted on the shortcut.</summary>
    bool Execute(AppShortcut shortcut);
}

internal static class PageCommands
{
    /// <summary>
    /// Run a page-level shortcut on <paramref name="page"/>. Pages share control
    /// names (RefreshButton, ListViewRadio and so on), so most need no code of
    /// their own. Returns false when the page has nothing for it.
    /// </summary>
    internal static bool Execute(Page? page, AppShortcut shortcut)
    {
        if (page == null) return false;
        if (page is IPageCommands own && own.Execute(shortcut)) return true;

        return shortcut switch
        {
            AppShortcut.Refresh => Click(page, "RefreshButton"),
            AppShortcut.ShowList => Check(page, "ListViewRadio") || Check(page, "ListModeRadio"),
            AppShortcut.ShowBoard => Check(page, "BoardViewRadio") || Check(page, "BoardModeRadio"),
            AppShortcut.ShowInbox => Check(page, "InboxViewRadio"),
            AppShortcut.ToggleFilters => Click(page, "FiltersButton"),
            _ => false,
        };
    }

    private static bool Click(FrameworkElement page, string name)
    {
        if (page.FindName(name) is not ButtonBase { IsEnabled: true, IsVisible: true } button) return false;
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        return true;
    }

    private static bool Check(FrameworkElement page, string name)
    {
        if (page.FindName(name) is not RadioButton { IsEnabled: true, IsVisible: true } radio) return false;
        radio.IsChecked = true;
        return true;
    }
}
