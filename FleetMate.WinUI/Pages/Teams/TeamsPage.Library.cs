using FleetMate.Core.Services.Teams;
using FleetMate.Core.Teams;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace FleetMate.WinUI.Pages.Teams;

/// <summary>
/// The Teams tab's library and copy commands: following a channel, saving a thread under a name and
/// collection in a popover anchored to what was clicked (never a dialog), the saved list, and every Copy
/// command. What is copied is built in Core (<see cref="TeamsThreadCopy"/>) and reaches the clipboard as
/// plain text only; message text is never rendered as anything but text.
/// </summary>
public sealed partial class TeamsPage
{
    private Flyout? _saveFlyout;
    private TextBox? _saveName;
    private TextBox? _saveCollection;
    private TextBlock? _saveHeading;
    private TextBlock? _saveError;
    private Button? _saveConfirm;
    private Button? _saveChoose;
    private TeamsSearchHit? _saveHit;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _announceTimer;
    private string _announced = "";

    // MARK: - Following

    /// <summary>Right-click or the menu key on a channel in the list: Follow or Unfollow.</summary>
    private void ChannelList_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        var row = RowOf<TeamsChannelRow>(e.OriginalSource) ?? ChannelList.SelectedItem as TeamsChannelRow;
        if (row is not { CanFollow: true }) return;
        e.Handled = true;
        var item = new MenuFlyoutItem
        {
            Text = row.FollowLabel,
            IsEnabled = ViewModel.CanSave,
            Icon = new FontIcon { Glyph = row.Node.IsFollowed ? "\uE735" : "\uE734" },
        };
        AutomationProperties.SetAutomationId(item, "TeamsFollowMenuItem");
        item.Click += async (_, _) => await ToggleFollowAsync(row.ChannelId!);
        ShowMenu(new MenuFlyout { Items = { item } }, sender, e, ChannelList.ContainerFromItem(row) as FrameworkElement);
    }

    private async void Follow_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CurrentChannel is { } channel) await ToggleFollowAsync(channel.ChannelId);
    }

    private async Task ToggleFollowAsync(string channelId)
    {
        if (await ViewModel.ToggleFollowAsync(channelId) is { } problem) Announce(problem);
    }

    private async void RetryLibrary_Click(object sender, RoutedEventArgs e) => await ViewModel.RetryLibraryAsync();

    private async void OpenSaved_Click(object sender, RoutedEventArgs e) => await ViewModel.ChooseScopeAsync(TeamsScope.Saved);

    private async void LoadMore_Click(object sender, RoutedEventArgs e) => await ViewModel.LoadMoreAsync();

    // MARK: - Threads in the list

    private void ResultsList_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        var row = RowOf<TeamsResultRow>(e.OriginalSource) ?? ResultsList.SelectedItem as TeamsResultRow;
        if (row == null) return;
        e.Handled = true;
        var anchor = ResultsList.ContainerFromItem(row) as FrameworkElement ?? ResultsList;
        var menu = new MenuFlyout();
        var read = new MenuFlyoutItem { Text = "Read Thread", Icon = new FontIcon { Glyph = "\uE8F2" } };
        read.Click += async (_, _) => await ViewModel.OpenThreadAsync(row);
        var copy = new MenuFlyoutItem { Text = "Copy Preview", Icon = new FontIcon { Glyph = "\uE8C8" } };
        copy.Click += (_, _) => Copy(ViewModel.PreviewText(row), "Copied preview.");
        var save = new MenuFlyoutItem
        {
            Text = ViewModel.BookmarkFor(row.Hit) == null ? "Save Thread" : "Edit Bookmark",
            IsEnabled = ViewModel.CanSave,
            Icon = new FontIcon { Glyph = "\uE74E" },
        };
        save.Click += (_, _) => ShowSaveFlyout(row.Hit, anchor);
        menu.Items.Add(read);
        menu.Items.Add(copy);
        menu.Items.Add(save);
        ShowMenu(menu, sender, e, anchor);
    }

    private void CopyPreview_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TeamsResultRow row) Copy(ViewModel.PreviewText(row), "Copied preview.");
    }

    private void SaveRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TeamsResultRow row } anchor) ShowSaveFlyout(row.Hit, anchor);
    }

    // MARK: - Saved threads

    private async void SavedList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || !_ready || SavedList.SelectedItem is not TeamsSavedRow row) return;
        if (row.Bookmark.Key == ViewModel.SelectedResult?.Hit.Key) return;
        await ViewModel.OpenSavedAsync(row);
    }

    /// <summary>Show the open thread's saved line selected, when it has one.</summary>
    private void SelectSavedRow()
    {
        if (!_ready) return;
        var key = ViewModel.SelectedResult?.Hit.Key;
        _syncing = true;
        SavedList.SelectedItem = key == null ? null : ViewModel.SavedRows.FirstOrDefault(r => r.Bookmark.Key == key);
        _syncing = false;
    }

    private void EditSaved_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not TeamsSavedRow row) return;
        ShowSaveFlyout(row.Bookmark.Reference, SavedList.ContainerFromItem(row) as FrameworkElement ?? SavedList);
    }

    private async void RemoveSaved_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not TeamsSavedRow row) return;
        Announce(await ViewModel.RemoveBookmarkAsync(row.Bookmark) ?? "Removed bookmark.");
    }

    private void SaveThread_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedResult is not { } row) return;
        ShowSaveFlyout(row.Hit, SaveThreadButton.IsInOverflow ? ThreadPanel : SaveThreadButton);
    }

    // MARK: - The save popover

    private void BuildSaveFlyout()
    {
        _saveHeading = new TextBlock { Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        _saveName = new TextBox { Header = "Name", MaxLength = TeamsBookmark.MaxTitle };
        _saveCollection = new TextBox { Header = "Collection", PlaceholderText = TeamsPresentation.DefaultCollection, MaxLength = TeamsBookmark.MaxCollection };
        _saveChoose = new Button { Content = "Choose", VerticalAlignment = VerticalAlignment.Bottom };
        _saveError = new TextBlock
        {
            Foreground = (Brush)Application.Current.Resources["SystemFillColorCautionBrush"],
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        var cancel = new Button { Content = "Cancel" };
        _saveConfirm = new Button { Content = "Save", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };

        AutomationProperties.SetAutomationId(_saveName, "TeamsSaveName");
        AutomationProperties.SetName(_saveName, "Name");
        AutomationProperties.SetAutomationId(_saveCollection, "TeamsSaveCollection");
        AutomationProperties.SetName(_saveCollection, "Collection");
        AutomationProperties.SetAutomationId(_saveChoose, "TeamsSaveChoose");
        AutomationProperties.SetName(_saveChoose, "Choose a collection");
        AutomationProperties.SetAutomationId(_saveError, "TeamsSaveError");
        AutomationProperties.SetLiveSetting(_saveError, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        AutomationProperties.SetAutomationId(cancel, "TeamsSaveCancel");
        AutomationProperties.SetName(cancel, "Cancel");
        AutomationProperties.SetAutomationId(_saveConfirm, "TeamsSaveConfirm");
        AutomationProperties.SetName(_saveConfirm, "Save");

        var collectionRow = new Grid { ColumnSpacing = 8 };
        collectionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        collectionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_saveChoose, 1);
        collectionRow.Children.Add(_saveCollection);
        collectionRow.Children.Add(_saveChoose);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(cancel);
        buttons.Children.Add(_saveConfirm);

        var panel = new StackPanel { Width = 340, Spacing = 12 };
        AutomationProperties.SetName(panel, "Save thread");
        panel.Children.Add(_saveHeading);
        panel.Children.Add(_saveName);
        panel.Children.Add(collectionRow);
        panel.Children.Add(new TextBlock
        {
            Text = "Saves its name, collection and a reference to the thread. Opening it loads the conversation again.",
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(_saveError);
        panel.Children.Add(buttons);

        _saveFlyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.Bottom };
        _saveFlyout.Opened += (_, _) =>
        {
            _saveName!.Focus(FocusState.Programmatic);
            _saveName.SelectAll();
        };
        cancel.Click += (_, _) => _saveFlyout.Hide();
        _saveConfirm.Click += async (_, _) => await ConfirmSaveAsync();
        _saveName.TextChanged += (_, _) => _saveConfirm.IsEnabled = !string.IsNullOrWhiteSpace(_saveName.Text);
        foreach (var box in new[] { _saveName, _saveCollection })
            box.KeyDown += async (_, e) =>
            {
                if (e.Key != Windows.System.VirtualKey.Enter || !_saveConfirm.IsEnabled) return;
                e.Handled = true;
                await ConfirmSaveAsync();
            };
        _saveChoose.Click += (_, _) =>
        {
            var menu = new MenuFlyout();
            var none = new MenuFlyoutItem { Text = TeamsPresentation.DefaultCollection };
            none.Click += (_, _) => _saveCollection!.Text = "";
            menu.Items.Add(none);
            foreach (var name in ViewModel.Collections)
            {
                var item = new MenuFlyoutItem { Text = name };
                item.Click += (_, _) => _saveCollection!.Text = name;
                menu.Items.Add(item);
            }
            menu.ShowAt(_saveChoose);
        };
    }

    /// <summary>Open the popover on <paramref name="anchor"/> to save <paramref name="hit"/>, or to change the name and collection it has.</summary>
    private void ShowSaveFlyout(TeamsSearchHit hit, FrameworkElement anchor)
    {
        if (!ViewModel.CanSave) return;
        if (_saveFlyout == null) BuildSaveFlyout();
        var existing = ViewModel.BookmarkFor(hit);
        _saveHit = hit;
        _saveHeading!.Text = existing == null ? "Save Thread" : "Edit Bookmark";
        var title = existing?.Title ?? new TeamsResultRow(hit).Title;
        _saveName!.Text = title.Length > TeamsBookmark.MaxTitle ? title[..TeamsBookmark.MaxTitle] : title;
        _saveCollection!.Text = existing?.Collection ?? "";
        _saveChoose!.Visibility = ViewModel.Collections.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _saveError!.Visibility = Visibility.Collapsed;
        _saveConfirm!.IsEnabled = !string.IsNullOrWhiteSpace(_saveName.Text);
        _saveFlyout!.ShowAt(anchor);
    }

    private async Task ConfirmSaveAsync()
    {
        if (_saveHit == null) return;
        if (await ViewModel.SaveBookmarkAsync(_saveHit, _saveName!.Text, _saveCollection!.Text) is { } problem)
        {
            _saveError!.Text = problem;
            _saveError.Visibility = Visibility.Visible;
            return;
        }
        _saveFlyout!.Hide();
        Announce("Saved thread.");
    }

    // MARK: - Copy

    private void CopyThread_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Thread is { } thread) Copy(thread.CopyText, "Copied thread.");
    }

    private void CopyMarkdown_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Thread is { } thread) Copy(thread.CopyMarkdown, "Copied thread as Markdown.");
    }

    private void CopyMessage_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TeamsMessageView message) Copy(message.CopyText, "Copied message.");
    }

    private void CopyMessageLink_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TeamsMessageView { Link: { } link }) Copy(link, "Copied message link.");
    }

    private void Message_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TeamsMessageView message) return;
        e.Handled = true;
        var menu = new MenuFlyout();
        void Add(string text, string glyph, string copied, string content)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => Copy(content, copied);
            menu.Items.Add(item);
        }
        Add("Copy Message", "\uE8C8", "Copied message.", message.CopyText);
        Add("Copy as Markdown", "\uE943", "Copied message as Markdown.", message.CopyMarkdown);
        if (message.Link is { } link) Add("Copy Message Link", "\uE71B", "Copied message link.", link);
        ShowMenu(menu, sender, e, sender as FrameworkElement);
    }

    private void Copy(string text, string announcement)
    {
        if (string.IsNullOrEmpty(text)) return;
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        Announce(announcement);
    }

    /// <summary>
    /// Say what just happened in the status area, which a screen reader reads aloud, and take it away
    /// again after a few seconds unless something else has replaced it.
    /// </summary>
    private void Announce(string text)
    {
        ViewModel.Notice = text;
        _announced = text;
        _announceTimer ??= DispatcherQueue.CreateTimer();
        _announceTimer.Stop();
        _announceTimer.Interval = TimeSpan.FromSeconds(4);
        _announceTimer.IsRepeating = false;
        _announceTimer.Tick -= ClearAnnouncement;
        _announceTimer.Tick += ClearAnnouncement;
        _announceTimer.Start();
    }

    private void ClearAnnouncement(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        if (ViewModel.Notice == _announced) ViewModel.Notice = "";
    }

    // MARK: - Helpers

    /// <summary>The row a context request came from: the clicked line, which carries its row as its data context.</summary>
    private static T? RowOf<T>(object source) where T : class => (source as FrameworkElement)?.DataContext as T;

    private static void ShowMenu(MenuFlyout menu, UIElement sender, ContextRequestedEventArgs e, FrameworkElement? anchor)
    {
        if (e.TryGetPosition(sender, out var point)) menu.ShowAt(sender, point);
        else menu.ShowAt(anchor ?? (FrameworkElement)sender);
    }
}
