using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FleetMate.Core.Config;
using FleetMate.Core.Services.Terminal;
using FleetMate.WinUI.Shell;
using Serilog;

namespace FleetMate.WinUI.Pages.Settings;

/// <summary>
/// Settings › Connections, Manage and Terminal: the values the WPF page
/// edits, drawn from <see cref="DesktopSettingsFields"/> and saved by
/// <see cref="DesktopSettings.Save"/>, so both apps write the same keys by
/// the same rules. Demo mode never saves.
/// </summary>
public sealed partial class SettingsEditViewModel : ObservableObject
{
    private readonly ManagedSettings _managed;
    private DesktopSettings _settings;

    public SettingsEditViewModel(ShellServices services)
    {
        _settings = DesktopSettings.From(services.Config);
        // Demo mode has no policy, so a capture never shows what this PC's policy happens to set.
        _managed = services.DemoMode ? ManagedSettings.None : ManagedSettings.Read();
        Connections = Cards(DesktopSettingsFields.ConnectionsFor(AppEdition.Current), Array.Empty<DesktopSettingToggle>());
        Manage = Cards(DesktopSettingsFields.Manage, DesktopSettingsFields.ManageToggles);
        // The agent command and auto-start have their own card, with a picker.
        Terminal = Cards(DesktopSettingsFields.Terminal.Where(f => f.Key != "AgentCommand").ToList(),
            DesktopSettingsFields.TerminalToggles.Where(t => t.Key != "AgentAutoStart").ToList());
        var terminal = services.Config.Terminal;
        (_agentChoice, _agentCustom) = AgentCommandPicker.FromSetting(_settings.AgentCommand, InstalledPreset);
        _agentAutoStart = _settings.AgentAutoStart;
        _agentCommandNote = terminal.AgentCommandFromPolicy || _managed.HasDefault("AgentCommand") ? ManagedSettings.DefaultNote : "";
        _agentAutoStartNote = terminal.AgentAutoStartFromPolicy || _managed.HasDefault("AgentAutoStart") ? ManagedSettings.DefaultNote : "";
        RepoDefaults = terminal.RepoDefaults.ToList();
        RestoreSessions = UserPreferences.TerminalRestoreSessions;
    }

    private ShellServices _services => App.Services;

    private bool InstalledPreset(string key) => _services.DemoMode || AgentCommands.IsInstalled(key, AgentCommands.FindInstalled);

    /// <summary>The picker's choices: Shell, Custom and each preset installed on this PC.</summary>
    public IReadOnlyList<AgentChoice> AgentChoices =>
        (_services.DemoMode ? AgentCommandPicker.Choices : AgentCommandPicker.InstalledChoices(InstalledPreset))
            .Select(c => new AgentChoice(c.Key, c.Label)).ToList();

    [ObservableProperty] private string _agentChoice;
    [ObservableProperty] private string _agentCustom;
    [ObservableProperty] private bool _agentAutoStart;
    [ObservableProperty] private string _agentCommandNote;
    [ObservableProperty] private string _agentAutoStartNote;

    public bool IsCustomAgent => AgentChoice == AgentCommandPicker.Custom;
    public bool HasAgentCommandNote => AgentCommandNote.Length > 0;
    public bool HasAgentAutoStartNote => AgentAutoStartNote.Length > 0;

    partial void OnAgentChoiceChanged(string value)
    {
        OnPropertyChanged(nameof(IsCustomAgent));
        Update(s => s with { AgentCommand = AgentCommandPicker.ToSetting(value, AgentCustom) });
    }

    partial void OnAgentCustomChanged(string value) =>
        Update(s => s with { AgentCommand = AgentCommandPicker.ToSetting(AgentChoice, value) });

    partial void OnAgentAutoStartChanged(bool value) => Update(s => s with { AgentAutoStart = value });

    partial void OnAgentCommandNoteChanged(string value) => OnPropertyChanged(nameof(HasAgentCommandNote));

    /// <summary>The organization's default repositories, which "Reset to defaults" restores.</summary>
    public IReadOnlyList<string> RepoDefaults { get; }

    /// <summary>Saved at once, like the other per-person terminal preferences.</summary>
    [ObservableProperty] private bool _restoreSessions;

    partial void OnRestoreSessionsChanged(bool value)
    {
        if (!_services.DemoMode) UserPreferences.SetTerminalRestoreSessions(value);
    }

    /// <summary>Whether this field's value is fixed by policy, and the note under it.</summary>
    internal bool IsManaged(string key) => _managed.IsManaged(key);

    internal string NoteFor(string key) =>
        _managed.IsManaged(key) ? ManagedSettings.ManagedNote
        : _managed.HasDefault(key) ? ManagedSettings.DefaultNote
        : "";

    public IReadOnlyList<SettingsCard> Connections { get; }
    public IReadOnlyList<SettingsCard> Manage { get; }
    public IReadOnlyList<SettingsCard> Terminal { get; }

    public bool CanSave => !_services.DemoMode;

    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private string _status = "";

    /// <summary>The SSH key's state, as the Manage section shows it.</summary>
    public string SshKeyStatus
    {
        get
        {
            var manage = _services.Config.Manage ?? new ManageConfig();
            return manage.HasSshKey
                ? $"Key found at {manage.ResolvedSshKeyPath}. Sessions connect as {manage.ResolvedSshUser}."
                : $"No key at {manage.ResolvedSshKeyPath}. Machine details and command runs need the fleet admin key; sessions and scanning still work without it.";
        }
    }

    internal void Update(Func<DesktopSettings, DesktopSettings> change)
    {
        _settings = change(_settings);
        IsDirty = true;
        Status = "";
    }

    [RelayCommand]
    private void Save()
    {
        if (!CanSave)
        {
            Status = "Demo mode does not save.";
            return;
        }
        try
        {
            using (var sink = new RegistrySettingsSink())
                _settings.Save(sink, _services.Config.Terminal);
            IsDirty = false;
            Status = "Saved. The app is connecting with the new settings.";
            // Rebuild the services from what was just written, as the WPF app does, so nothing needs a restart.
            App.Current.Window?.DispatcherQueue.TryEnqueue(App.Current.ReloadConfiguration);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[settings] Could not save settings");
            Status = $"Could not save: {ex.Message}";
        }
    }

    private IReadOnlyList<SettingsCard> Cards(IReadOnlyList<DesktopSettingField> fields, IReadOnlyList<DesktopSettingToggle> toggles) =>
        fields.Select(f => f.Card).Concat(toggles.Select(t => t.Card)).Distinct()
            .Select(card => new SettingsCard(card,
                fields.Where(f => f.Card == card).Select(f => new SettingsFieldViewModel(this, f, f.Get(_settings))).ToList(),
                toggles.Where(t => t.Card == card).Select(t => new SettingsToggleViewModel(this, t, t.Get(_settings))).ToList()))
            .ToList();
}

/// <summary>A titled group of fields and switches.</summary>
public sealed record AgentChoice(string Key, string Label);

public sealed record SettingsCard(string Title, IReadOnlyList<SettingsFieldViewModel> Fields, IReadOnlyList<SettingsToggleViewModel> Toggles);

public sealed partial class SettingsFieldViewModel : ObservableObject
{
    private readonly SettingsEditViewModel _owner;
    private readonly DesktopSettingField _field;

    public SettingsFieldViewModel(SettingsEditViewModel owner, DesktopSettingField field, string value)
    {
        _owner = owner;
        _field = field;
        _value = value;
    }

    public string Key => _field.Key;
    public string Label => _field.Label;
    public bool IsReadOnly => _owner.IsManaged(_field.Key);
    public string Note => _owner.NoteFor(_field.Key);
    public bool HasNote => Note.Length > 0;
    public bool CanBrowse => BrowseKind != null && !IsReadOnly;
    public string BrowseAutomationId => $"Settings{_field.Key}Browse";

    /// <summary>The kind of file this field names, for its Browse button; null when it takes text.</summary>
    public string? BrowseKind => _field.Key switch
    {
        "ManageRosterPath" => "csv",
        "ManageCommandsPath" => "yaml",
        "SecureShellKeyPath" => "any",
        _ => null,
    };
    public string Placeholder => _field.Placeholder;
    public bool Multiline => _field.Multiline;
    public double MinHeight => _field.Multiline ? 96 : 0;
    public string AutomationId => $"Settings{_field.Key}";

    [ObservableProperty] private string _value;

    partial void OnValueChanged(string value) => _owner.Update(s => _field.Set(s, value));
}

public sealed partial class SettingsToggleViewModel : ObservableObject
{
    private readonly SettingsEditViewModel _owner;
    private readonly DesktopSettingToggle _toggle;

    public SettingsToggleViewModel(SettingsEditViewModel owner, DesktopSettingToggle toggle, bool value)
    {
        _owner = owner;
        _toggle = toggle;
        _isOn = value;
    }

    public string Label => _toggle.Label;
    public string AutomationId => $"Settings{_toggle.Key}";

    [ObservableProperty] private bool _isOn;

    partial void OnIsOnChanged(bool value) => _owner.Update(s => _toggle.Set(s, value));
}
