using FleetMate.Core.Config;
using FleetMate.Core.Navigation;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace FleetMate.WinUI;

// The keys FleetMate for Mac keeps in its menus, from the shared table
// (AppShortcutTable): Back and Forward over tabs and sub-tabs, next and
// previous tab, list or board, filters, refresh, text size, Recent Activity
// and Settings. Ctrl+1 to Ctrl+9 (tabs) and the terminal's keys sit beside
// them in MainWindow.xaml.cs and MainWindow.Terminal.cs.
public sealed partial class MainWindow
{
    private readonly TabHistory _history = new();
    private NavigationLocation? _location;
    private bool _navigatingHistory;
    private IShellSections? _sectionPage;

    private void InitShortcuts()
    {
        // Zoom and Text size are one setting, as on Mac; a zoom saved by
        // the earlier WPF app before they were joined carries over once.
        if (!App.Services.DemoMode && ZoomScale.CarryOver(UserPreferences.HasTextScale, ZoomScale.Load) is { } legacy)
            UserPreferences.SetTextScale(legacy);

        foreach (var binding in AppShortcutTable.Bindings)
        {
            foreach (var key in VirtualKeys(binding.Key))
            {
                var accelerator = new KeyboardAccelerator { Key = key, Modifiers = Modifiers(binding.Modifiers) };
                var shortcut = binding.Shortcut;
                accelerator.Invoked += (_, e) => e.Handled = RunShortcut(shortcut);
                RootGrid.KeyboardAccelerators.Add(accelerator);
            }
        }

        BackButton.IsEnabled = false;
        ForwardButton.IsEnabled = false;
        ToolTipService.SetToolTip(BackButton, $"Back ({AppShortcutTable.Display(AppShortcut.Back)})");
        ToolTipService.SetToolTip(ForwardButton, $"Forward ({AppShortcutTable.Display(AppShortcut.Forward)})");
        ToolTipService.SetToolTip(SettingsButton, $"Settings ({AppShortcutTable.Display(AppShortcut.Settings)})");
        // A toolbar button for Settings where the tab bar, and its Settings item, is not shown.
        SettingsButton.Visibility = _edition.HasSingleTab ? Visibility.Visible : Visibility.Collapsed;

        // The mouse's back and forward buttons move through history too, even over a control that handled the press.
        RootGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(RootGrid_PointerPressed), handledEventsToo: true);

        TextScaleState.Changed += _ => DispatcherQueue.TryEnqueue(ApplyTextScale);
        ApplyTextScale();
    }

    private static IEnumerable<VirtualKey> VirtualKeys(string name)
    {
        if (name.Length == 1 && char.IsDigit(name[0]))
        {
            var digit = name[0] - '0';
            yield return VirtualKey.Number0 + digit;
            yield return VirtualKey.NumberPad0 + digit;
        }
        else if (name.Length == 1 && char.IsLetter(name[0]))
            yield return Enum.Parse<VirtualKey>(name);
        else switch (name)
        {
            case "Plus":
                yield return (VirtualKey)187;
                yield return VirtualKey.Add;
                break;
            case "Minus":
                yield return (VirtualKey)189;
                yield return VirtualKey.Subtract;
                break;
            case "Comma":
                yield return (VirtualKey)188;
                break;
            case "BrowserBack":
                yield return VirtualKey.GoBack;
                break;
            case "BrowserForward":
                yield return VirtualKey.GoForward;
                break;
            default:
                yield return Enum.Parse<VirtualKey>(name);
                break;
        }
    }

    private static VirtualKeyModifiers Modifiers(ShortcutModifiers modifiers)
    {
        var result = VirtualKeyModifiers.None;
        if (modifiers.HasFlag(ShortcutModifiers.Control)) result |= VirtualKeyModifiers.Control;
        if (modifiers.HasFlag(ShortcutModifiers.Shift)) result |= VirtualKeyModifiers.Shift;
        if (modifiers.HasFlag(ShortcutModifiers.Alt)) result |= VirtualKeyModifiers.Menu;
        return result;
    }

    private void RootGrid_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var kind = e.GetCurrentPoint(RootGrid).Properties.PointerUpdateKind;
        if (kind == PointerUpdateKind.XButton1Pressed) e.Handled = RunShortcut(AppShortcut.Back);
        else if (kind == PointerUpdateKind.XButton2Pressed) e.Handled = RunShortcut(AppShortcut.Forward);
    }

    private bool RunShortcut(AppShortcut shortcut)
    {
        switch (shortcut)
        {
            case AppShortcut.Back:
                return _location is { } here && MoveInHistory(_history.Back(here));
            case AppShortcut.Forward:
                return _location is { } there && MoveInHistory(_history.Forward(there));
            case AppShortcut.NextTab:
                CycleTab(1);
                return true;
            case AppShortcut.PreviousTab:
                CycleTab(-1);
                return true;
            case AppShortcut.ZoomIn:
                TextScaleState.Set(AppTextScale.ZoomIn(TextScaleState.Current));
                return true;
            case AppShortcut.ZoomOut:
                TextScaleState.Set(AppTextScale.ZoomOut(TextScaleState.Current));
                return true;
            case AppShortcut.ActualSize:
                TextScaleState.Set(AppTextScale.Default);
                return true;
            case AppShortcut.ActivityLog:
                FleetMate.WinUI.Activity.ActivityLogWindow.ShowSingle();
                return true;
            case AppShortcut.Settings:
                ShowPanel(ShellPages.Settings);
                return true;
            case AppShortcut.ShowList:
                return SelectViewMode("list");
            case AppShortcut.ShowBoard:
                return SelectViewMode("board");
            case AppShortcut.Refresh:
                // Sign-in is the thing in the way when it is showing; otherwise the page reloads.
                if (App.Services.TdxSession.ShowsSignIn)
                {
                    _ = RetrySignInAsync();
                    return true;
                }
                return PageCommands.Execute(NavFrame.Content as Page, shortcut);
            default:
                // Filters and the Tickets Inbox belong to the page showing.
                return PageCommands.Execute(NavFrame.Content as Page, shortcut);
        }
    }

    /// <summary>List or Board, on the tab that has them.</summary>
    private bool SelectViewMode(string mode)
    {
        if (TicketsTools.Visibility != Visibility.Visible) return false;
        RequestViewMode(mode);
        return true;
    }

    // MARK: - History

    /// <summary>Called when a tab or sub-tab shows, so Back knows where it came from.</summary>
    private void RecordVisit(NavigationLocation to)
    {
        if (!_navigatingHistory && _location is { } from) _history.Visit(from, to);
        _location = to;
        UpdateHistoryButtons();
    }

    /// <summary>Follow the page showing: its sub-tab changes are steps in history, as a tab change is.</summary>
    private void WatchSections()
    {
        if (_sectionPage != null) _sectionPage.SectionChanged -= OnSectionChanged;
        _sectionPage = NavFrame.Content as IShellSections;
        if (_sectionPage != null) _sectionPage.SectionChanged += OnSectionChanged;
    }

    private void OnSectionChanged(object? sender, EventArgs e)
    {
        if (CurrentTab is { } tab) RecordVisit(new NavigationLocation(tab, _sectionPage?.CurrentSection));
    }

    private void UpdateHistoryButtons()
    {
        BackButton.IsEnabled = _history.CanGoBack;
        ForwardButton.IsEnabled = _history.CanGoForward;
    }

    private bool MoveInHistory(NavigationLocation? target)
    {
        if (target is not { } place) return false;
        _navigatingHistory = true;
        try
        {
            if (place.Tab == ShellPages.Settings) ShowPanel(ShellPages.Settings);
            else NavigateToTab(place.Tab);
            // A sub-tab that has since gone leaves the tab on whichever it shows.
            if (place.Section != null) _sectionPage?.ShowSection(place.Section);
            if (CurrentTab is { } tab) _location = new NavigationLocation(tab, _sectionPage?.CurrentSection);
        }
        finally
        {
            _navigatingHistory = false;
        }
        UpdateHistoryButtons();
        return true;
    }

    /// <summary>Next or previous tab in tab-bar order, wrapping round.</summary>
    private void CycleTab(int offset)
    {
        if (_tabs.Count == 0) return;
        var current = CurrentTab is { } tab ? _tabs.ToList().IndexOf(tab) : -1;
        var next = current < 0 ? (offset > 0 ? 0 : _tabs.Count - 1) : (current + offset + _tabs.Count) % _tabs.Count;
        NavigateToTab(_tabs[next]);
    }

    // MARK: - Text size

    private void ZoomHost_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyTextScale();

    /// <summary>
    /// Scale the page area; the toolbar keeps its size, as on Mac. The frame is
    /// laid out in 1/scale of the room and drawn at scale, so it still fills it.
    /// </summary>
    private void ApplyTextScale()
    {
        var scale = TextScaleState.Current;
        if (AppTextScale.IsDefault(scale) || ZoomHost.ActualWidth <= 0 || ZoomHost.ActualHeight <= 0)
        {
            NavFrame.RenderTransform = null;
            NavFrame.Width = NavFrame.Height = double.NaN;
            NavFrame.HorizontalAlignment = HorizontalAlignment.Stretch;
            NavFrame.VerticalAlignment = VerticalAlignment.Stretch;
            return;
        }
        NavFrame.RenderTransform = new Microsoft.UI.Xaml.Media.ScaleTransform { ScaleX = scale, ScaleY = scale };
        NavFrame.HorizontalAlignment = HorizontalAlignment.Left;
        NavFrame.VerticalAlignment = VerticalAlignment.Top;
        NavFrame.Width = ZoomHost.ActualWidth / scale;
        NavFrame.Height = ZoomHost.ActualHeight / scale;
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => ShowPanel(ShellPages.Settings);
}
