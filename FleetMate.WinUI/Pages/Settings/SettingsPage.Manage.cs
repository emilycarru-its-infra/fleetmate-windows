using FleetMate.Core.Services.Manage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages.Settings;

/// <summary>
/// Settings › Manage › Remote access: the Remote Desktop account's password,
/// kept encrypted for this Windows account by <see cref="RdpCredentialStore"/>
/// and never in the registry. Demo mode shows "none stored" and saves nothing.
/// </summary>
public sealed partial class SettingsPage
{
    private PasswordBox _rdpPassword = null!;
    private TextBlock _rdpStatus = null!;
    private Button _rdpSave = null!;
    private Button _rdpClear = null!;

    private void InitializeManageCards()
    {
        var card = new Border { Style = (Style)Resources["SettingsCardStyle"] };
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new TextBlock { Text = "Remote Desktop password", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });

        _rdpPassword = new PasswordBox { Header = "Stored password", PlaceholderText = "Password for the Remote Desktop account" };
        AutomationProperties.SetAutomationId(_rdpPassword, "SettingsRdpPassword");
        stack.Children.Add(_rdpPassword);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _rdpSave = new Button { Content = "Save password" };
        AutomationProperties.SetAutomationId(_rdpSave, "SettingsRdpPasswordSave");
        _rdpSave.Click += (_, _) =>
        {
            if (Services.DemoMode || string.IsNullOrEmpty(_rdpPassword.Password)) return;
            new RdpCredentialStore().Save(_rdpPassword.Password);
            _rdpPassword.Password = "";
            RefreshRdpCredentialStatus();
        };
        _rdpClear = new Button { Content = "Clear" };
        AutomationProperties.SetAutomationId(_rdpClear, "SettingsRdpPasswordClear");
        _rdpClear.Click += (_, _) =>
        {
            if (Services.DemoMode) return;
            new RdpCredentialStore().Delete();
            _rdpPassword.Password = "";
            RefreshRdpCredentialStatus();
        };
        buttons.Children.Add(_rdpSave);
        buttons.Children.Add(_rdpClear);
        stack.Children.Add(buttons);

        _rdpStatus = new TextBlock { Style = (Style)Resources["SecondaryCaption"], TextWrapping = TextWrapping.Wrap };
        stack.Children.Add(_rdpStatus);
        card.Child = stack;
        ManageExtrasPanel.Children.Add(card);
    }

    private void RefreshRdpCredentialStatus()
    {
        var stored = !Services.DemoMode && new RdpCredentialStore().HasCredential;
        _rdpStatus.Text = stored
            ? "A password is stored, encrypted for your Windows account. Remote Desktop opens without a prompt."
            : "No password stored. Remote Desktop will prompt for the account password each time.";
        _rdpClear.IsEnabled = stored;
        _rdpSave.IsEnabled = !Services.DemoMode;
    }
}
