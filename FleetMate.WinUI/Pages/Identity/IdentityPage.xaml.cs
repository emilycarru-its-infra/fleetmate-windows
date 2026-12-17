using FleetMate.Core.Identity;
using FleetMate.Core.Models.Identity;
using FleetMate.Core.Shared;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

namespace FleetMate.WinUI.Pages.Identity;

/// <summary>
/// The Identity tab: device groups (expand one to see its devices) and the
/// Users search with its inspector. The toolbar search field filters groups
/// as you type and, on the Users view, looks people up on Enter. The logic is
/// <see cref="IdentityViewModel"/>'s.
/// </summary>
public sealed partial class IdentityPage : Page, Shell.ICaptureViews, Shell.IShellSections
{
    private bool _loaded;

    public IdentityPage()
    {
        ViewModel = new IdentityViewModel(App.Services.Identity);
        InitializeComponent();
        AgentHandOff.AttachButton(UserAgentButton, () => ViewModel.SelectedUser is { } user ? AgentContexts.User(user.User) : null, requiresTerminal: true);
        AgentHandOff.AttachRowMenu(UsersList, item => item is UserRow user ? AgentContexts.User(user.User) : null);
        GroupsRepeater.ContextRequested += GroupsRepeater_ContextRequested;
        AgentHandOff.AttachDrag(UsersList, item => item is UserRow user ? AgentContexts.User(user.User) : null);
        MainWindow.SearchChanged += OnToolbarSearchChanged;
        MainWindow.SearchSubmitted += OnToolbarSearchSubmitted;
    }

    public IdentityViewModel ViewModel { get; }

    private Visibility ConfiguredVisibility => ViewModel.IsConfigured ? Visibility.Visible : Visibility.Collapsed;
    private Visibility NotConfiguredVisibility => ViewModel.IsConfigured ? Visibility.Collapsed : Visibility.Visible;

    private bool OnUsers => UsersPanel.Visibility == Visibility.Visible;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        // A capture walks every view each pass; each pass starts on the groups.
        if (App.Services.DemoMode) ShowGroups();
        if (_loaded || !ViewModel.IsConfigured) return;
        _loaded = true;
        await ViewModel.LoadGroupsAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ViewModel.CancelMemberLoads();
    }

    // MARK: - Views

    /// <summary>
    /// Select Device groups so the selector and the panel agree. Only the
    /// selector's SelectedItem is set: also toggling each item's IsSelected
    /// by hand made the selector hang when it moved off Users.
    /// </summary>
    private void ShowGroups()
    {
        Views.SelectedItem = GroupsItem;
        GroupsPanel.Visibility = ConfiguredVisibility;
        UsersPanel.Visibility = Visibility.Collapsed;
    }

    private void Views_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var users = Equals(sender.SelectedItem?.Tag, "users");
        GroupsPanel.Visibility = !users && ViewModel.IsConfigured ? Visibility.Visible : Visibility.Collapsed;
        UsersPanel.Visibility = users && ViewModel.IsConfigured ? Visibility.Visible : Visibility.Collapsed;
        SectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? SectionChanged;

    string? Shell.IShellSections.CurrentSection => Views.SelectedItem?.Tag as string;

    bool Shell.IShellSections.ShowSection(string section)
    {
        var item = Views.Items.FirstOrDefault(i => Equals(i.Tag, section));
        if (item == null) return false;
        Views.SelectedItem = item;
        return true;
    }

    private void Inspector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var tag = sender.SelectedItem?.Tag as string ?? "properties";
        PropertiesView.Visibility = tag == "properties" ? Visibility.Visible : Visibility.Collapsed;
        DevicesView.Visibility = tag == "devices" ? Visibility.Visible : Visibility.Collapsed;
        GroupsView.Visibility = tag == "groups" ? Visibility.Visible : Visibility.Collapsed;
    }

    // MARK: - Toolbar search

    private void OnToolbarSearchChanged(object? sender, string text)
    {
        if (OnUsers) ViewModel.UserQuery = text;
        else ViewModel.GroupFilter = text;
    }

    private async void OnToolbarSearchSubmitted(object? sender, string text)
    {
        if (!OnUsers) return;
        ViewModel.UserQuery = text;
        await ViewModel.SearchUsersAsync();
    }

    // MARK: - Groups

    /// <summary>A member row's background: tinted when it matches the filter, as on FleetMate for Mac.</summary>
    public static Brush MemberBackground(bool match) => (Brush)Application.Current.Resources[
        match ? "AccentFillColorTertiaryBrush" : "SubtleFillColorSecondaryBrush"];

    /// <summary>
    /// A group's menu: Copy and Send to Agent, then Add Member and Deploy. Both
    /// write to live systems, so each asks first (see <see cref="IdentityGroupActions"/>).
    /// </summary>
    private void GroupsRepeater_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (args.OriginalSource is not FrameworkElement source || source.DataContext is not GroupRow row) return;
        args.Handled = true;
        var menu = new MenuFlyout();
        foreach (var item in AgentHandOff.MenuItems(() => [AgentContexts.Group(row.Group)], source)) menu.Items.Add(item);
        menu.Items.Add(new MenuFlyoutSeparator());
        var add = new MenuFlyoutItem { Text = IdentityGroupActions.AddMemberMenu, Icon = new FontIcon { Glyph = "\uE8FA" } };
        AutomationProperties.SetAutomationId(add, "IdentityAddMemberMenuItem");
        add.Click += async (_, _) => await AddMemberAsync(row);
        menu.Items.Add(add);
        var deploy = new MenuFlyoutItem { Text = IdentityGroupActions.DeployMenu, Icon = new FontIcon { Glyph = "\uE7B8" } };
        AutomationProperties.SetAutomationId(deploy, "IdentityDeployRemediationMenuItem");
        deploy.Click += async (_, _) => await DeployAsync(row);
        menu.Items.Add(deploy);
        if (args.TryGetPosition(source, out var point)) menu.ShowAt(source, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(source);
    }

    private async Task AddMemberAsync(GroupRow row)
    {
        var box = new TextBox { PlaceholderText = IdentityGroupActions.AddMemberField };
        AutomationProperties.SetName(box, IdentityGroupActions.AddMemberField);
        AutomationProperties.SetAutomationId(box, "IdentityAddMemberObjectId");
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = IdentityGroupActions.AddMemberPrompt(row.Name), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(box);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = IdentityGroupActions.AddMemberTitle,
            Content = panel,
            PrimaryButtonText = IdentityGroupActions.AddMemberButton,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (IdentityGroupActions.ParseObjectId(box.Text) is not { } objectId)
        {
            await ShowResultAsync(IdentityGroupActions.AddMemberTitle, IdentityGroupActions.AddFailed("enter the object id of a user or device."));
            return;
        }
        await ShowResultAsync(IdentityGroupActions.AddMemberTitle, (await ViewModel.AddMemberAsync(row, objectId)).Message);
    }

    private async Task DeployAsync(GroupRow row)
    {
        if (!await ConfirmAsync(IdentityGroupActions.DeployPrompt(row.Name), IdentityGroupActions.DeployButton, IdentityGroupActions.DeployTitle)) return;
        await ShowResultAsync(IdentityGroupActions.DeployTitle, (await ViewModel.DeployCimianPushAsync(row)).Message);
    }

    private async Task ShowResultAsync(string title, string message) =>
        await new ContentDialog { XamlRoot = XamlRoot, Title = title, Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }, CloseButtonText = "OK" }.ShowAsync();

    // MARK: - Users

    private void UsersList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel.SelectedUser = UsersList.SelectedItem as UserRow;

    private async void ToggleAccount_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedUser is not { } row) return;
        var verb = row.User.AccountEnabled == false ? "Enable" : "Disable";
        if (!await ConfirmAsync($"{verb} the account {row.UserPrincipalName}?", verb)) return;
        await ViewModel.ToggleAccountAsync();
    }

    private async void RemoveGroup_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not EntraGroup group || ViewModel.SelectedUser is not { } row) return;
        if (!await ConfirmAsync($"Remove {row.DisplayName} from '{group.DisplayName}'?", "Remove")) return;
        await ViewModel.RemoveFromGroupAsync(group);
    }

    private async Task<bool> ConfirmAsync(string message, string action, string? title = null)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title ?? action,
            Content = message,
            PrimaryButtonText = action,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    // MARK: - Binding helpers

    public static Visibility Hide(bool on) => on ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility Show(string? text) => string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;

    public static bool HasText(string? text) => !string.IsNullOrWhiteSpace(text);

    public static Brush StateBrush(AccountState state) => (Brush)Application.Current.Resources[state switch
    {
        AccountState.Active => "SystemFillColorSuccessBrush",
        AccountState.Disabled => "SystemFillColorCriticalBrush",
        _ => "SystemFillColorNeutralBrush",
    }];

    public static string DeviceDetail(string? os, string? version, string? serial) =>
        string.Join(" · ", new[] { $"{os} {version}".Trim(), serial }.Where(p => !string.IsNullOrWhiteSpace(p)));

    // MARK: - QA capture

    public IReadOnlyList<string> CaptureViews { get; } = new[] { "groups-expanded", "users", "users-devices", "users-groups" };

    public async Task ShowCaptureViewAsync(string view)
    {
        switch (view)
        {
            case "groups-expanded":
                ShowGroups();
                await ViewModel.MembersLoaded;
                if (ViewModel.Groups.FirstOrDefault() is { } first && !first.IsExpanded)
                    await first.ToggleCommand.ExecuteAsync(null);
                break;
            case "users":
                Views.SelectedItem = UsersItem;
                ViewModel.UserQuery = "a";
                await ViewModel.SearchUsersAsync();
                UsersList.SelectedIndex = 0;
                Inspector.SelectedItem = Inspector.Items[0];
                break;
            case "users-devices":
                Inspector.SelectedItem = Inspector.Items[1];
                break;
            case "users-groups":
                Inspector.SelectedItem = Inspector.Items[2];
                break;
        }
    }
}
