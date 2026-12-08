using FleetMate.Core.Config;
using FleetMate.Core.Models.Devices;
using FleetMate.Core.Services.Devices;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages.Settings;

/// <summary>
/// Settings › Enrollment: where the enrollment records joined into Devices come
/// from. Windows registrations are read through the Devices connection; Mac,
/// iPad and iPhone records from the Apple School and Business Manager API
/// profiles added here. The key ID and private key go straight into Windows
/// Credential Manager; the key file itself is not kept or copied anywhere. The
/// wording and rules are <see cref="EnrollmentSettings"/>'s, shared with WPF.
/// Demo mode lists no profiles and saves nothing.
/// </summary>
public sealed partial class SettingsPage
{
    private readonly AppleOrgCredentialStore _appleStore = new();

    private sealed record AppleProfileItem(AppleOrgProfile Profile, string Display)
    {
        public override string ToString() => Display;
    }

    private void InitializeEnrollment()
    {
        EnrollmentSubtitle.Text = EnrollmentSettings.Subtitle;
        EnrollmentRecordsNote.Text = EnrollmentSettings.RecordsNote;
        EnrollmentProfilesNote.Text = EnrollmentSettings.ProfilesNote;
    }

    private void RefreshAppleProfiles()
    {
        var count = 0;
        try
        {
            var profiles = Services.DemoMode ? new List<AppleOrgProfile>() : _appleStore.Profiles();
            count = profiles.Count;
            var lines = EnrollmentSettings.ProfileLines(profiles);
            AppleProfilesList.ItemsSource = profiles.Select((p, i) => new AppleProfileItem(p, lines[i])).ToList();
            AppleProfilesEmptyText.Visibility = Show(profiles.Count == 0);
            RemoveAppleProfileButton.Visibility = Show(profiles.Count > 0);
        }
        catch (Exception ex)
        {
            AppleProfileStatusText.Text = $"Could not read Credential Manager: {ex.Message}";
        }
        ShowEnrollmentSources(count);
    }

    /// <summary>The two sources of enrollment records and whether each is connected.</summary>
    private void ShowEnrollmentSources(int appleProfiles)
    {
        var graph = !string.IsNullOrWhiteSpace(Services.Config.Graph?.TenantId);
        var off = !Services.DemoMode && !AppModules.IsOn(UserPreferences.HiddenModules, AppModules.Enrollment);
        EnrollmentSourcesPanel.Children.Clear();
        if (off)
            EnrollmentSourcesPanel.Children.Add(new TextBlock { Text = EnrollmentSettings.SwitchedOffNote, Style = (Style)Resources["SecondaryCaption"], TextWrapping = TextWrapping.Wrap });
        foreach (var source in EnrollmentSettings.Sources(graph, appleProfiles))
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(Glyph(source.Glyph, 16, top: 2));
            var text = new StackPanel { Spacing = 1 };
            text.Children.Add(new TextBlock { Text = source.Title, FontWeight = FontWeights.SemiBold });
            text.Children.Add(Secondary(source.Detail));
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            EnrollmentSourcesPanel.Children.Add(row);
        }
    }

    private async void BrowseAppleKey_Click(object sender, RoutedEventArgs e)
    {
        if (await Shell.FilePickers.PickFileAsync(EnrollmentSettings.KeyFileExtensions) is { } path) AppleKeyPathBox.Text = path;
    }

    private void AddAppleProfile_Click(object sender, RoutedEventArgs e)
    {
        var name = AppleProfileNameBox.Text.Trim();
        var clientId = AppleClientIdBox.Text.Trim();
        var keyId = AppleKeyIdBox.Text.Trim();
        if (EnrollmentSettings.Validate(name, clientId, keyId, AppleKeyPathBox.Text) is { } problem)
        {
            AppleProfileStatusText.Text = problem;
            return;
        }
        if (Services.DemoMode)
        {
            AppleProfileStatusText.Text = "Demo mode does not save.";
            return;
        }
        try
        {
            _appleStore.Save(name, clientId, keyId, File.ReadAllText(AppleKeyPathBox.Text));
            AppleProfileStatusText.Text = EnrollmentSettings.Saved(new AppleOrgProfile(name, clientId));
            AppleProfileNameBox.Text = AppleClientIdBox.Text = AppleKeyIdBox.Text = AppleKeyPathBox.Text = "";
            RefreshAppleProfiles();
        }
        catch (Exception ex)
        {
            AppleProfileStatusText.Text = $"Not saved: {ex.Message}";
        }
    }

    private async void RemoveAppleProfile_Click(object sender, RoutedEventArgs e)
    {
        if (AppleProfilesList.SelectedItem is not AppleProfileItem item) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Remove Profile",
            Content = EnrollmentSettings.RemoveQuestion(item.Profile),
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        _appleStore.Delete(item.Profile.Name);
        AppleProfileStatusText.Text = EnrollmentSettings.Removed(item.Profile.Name);
        RefreshAppleProfiles();
    }
}
