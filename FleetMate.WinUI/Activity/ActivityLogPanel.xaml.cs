using System.Diagnostics;
using FleetMate.Core.Config;
using FleetMate.Core.Services.Activity;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Serilog;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace FleetMate.WinUI.Activity;

/// <summary>
/// The Activity Log: what FleetMate asked each service to do and each request
/// made for it. Search, and a level that narrows it to what needs attention,
/// act on <see cref="ActivityLogView"/> in Core. Copy and Export write the
/// masked entries; Open Log Folder shows where the log files are.
/// </summary>
public sealed partial class ActivityLogPanel : UserControl
{
    private readonly DispatcherQueueTimer _coalesce;
    private readonly DispatcherQueueTimer _copied;
    private IReadOnlyList<ActivityAction> _actions = Array.Empty<ActivityAction>();
    private Guid? _selected;
    private bool _reloading;

    /// <summary>The window the panel is in, so a file picker opens in front of it.</summary>
    public nint WindowHandle { get; set; }

    public ActivityLogPanel()
    {
        InitializeComponent();
        // Each edition names itself.
        ToolTipService.SetToolTip(OpenLogFolderButton, $"Open the folder {AppEdition.Current.Name} writes its log files to");
        MemoryNote.Text = $"Kept in memory only and cleared when {AppEdition.Current.Name} quits. Headers, query strings and request bodies are never recorded.";
        _coalesce = DispatcherQueue.CreateTimer();
        _coalesce.Interval = TimeSpan.FromMilliseconds(300);
        _coalesce.IsRepeating = false;
        _coalesce.Tick += (_, _) => Reload();
        _copied = DispatcherQueue.CreateTimer();
        _copied.Interval = TimeSpan.FromSeconds(1.5);
        _copied.IsRepeating = false;
        _copied.Tick += (_, _) => CopyButton.Content = "Copy Masked";
        Loaded += (_, _) =>
        {
            ActivityLog.Shared.Changed += OnLogChanged;
            Reload();
        };
        Unloaded += (_, _) => ActivityLog.Shared.Changed -= OnLogChanged;
    }

    /// <summary>The colour a failed action or request is written in; the wording says it too.</summary>
    public static Brush ResultBrush(bool needsAttention) =>
        Application.Current.Resources.TryGetValue(needsAttention ? "SystemFillColorCautionBrush" : "TextFillColorPrimaryBrush", out var value)
            && value is Brush brush
            ? brush
            : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

    /// <summary>Select the newest action that made requests, so its requests show.</summary>
    public void SelectFirstWithRequests()
    {
        if (ActionsList.ItemsSource is IEnumerable<ActivityActionRow> rows
            && rows.FirstOrDefault(r => r.RequestCount > 0) is { } row)
            ActionsList.SelectedItem = row;
    }

    private bool NeedsAttentionOnly => LevelBox.SelectedIndex == 1;

    private void OnLogChanged(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(() => { if (!_coalesce.IsRunning) _coalesce.Start(); });

    private void Reload()
    {
        _actions = ActivityLog.Shared.Snapshot();
        var rows = ActivityLogView.Rows(_actions, SearchBox.Text, NeedsAttentionOnly);

        // Replacing the list clears its selection; keep the action being read.
        _reloading = true;
        try
        {
            ActionsList.ItemsSource = rows;
            var keep = rows.FirstOrDefault(r => r.Id == _selected);
            if (keep != null) ActionsList.SelectedItem = keep;
            ShowRequests(keep?.Action, rows.Count);
        }
        finally
        {
            _reloading = false;
        }
        SummaryText.Text = ActivityLogView.Summary(_actions.Count, rows.Count, _actions.Count(a => a.NeedsAttention));
    }

    private void ShowRequests(ActivityAction? action, int shown)
    {
        RequestsList.ItemsSource = action?.Requests.Select(ActivityRequestRow.From).ToList();
        RequestsPlaceholder.Text = ActivityLogView.Placeholder(_actions.Count, shown);
        RequestsPlaceholder.Visibility = action == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => Reload();

    private void LevelBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) Reload();
    }

    private void ActionsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_reloading) return;
        var row = ActionsList.SelectedItem as ActivityActionRow;
        _selected = row?.Id;
        ShowRequests(row?.Action, (ActionsList.ItemsSource as IReadOnlyCollection<ActivityActionRow>)?.Count ?? 0);
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        var package = new DataPackage();
        package.SetText(ActivityLogView.MaskedExport(_actions, SearchBox.Text, NeedsAttentionOnly));
        Clipboard.SetContent(package);
        CopyButton.Content = "Copied";
        _copied.Start();
    }

    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.Downloads,
                SuggestedFileName = $"{AppEdition.Current.Name} Activity Log",
            };
            picker.FileTypeChoices.Add("Text file", new List<string> { ".txt" });
            InitializeWithWindow.Initialize(picker, WindowHandle != 0 ? WindowHandle : WindowNative.GetWindowHandle(App.Current.Window));
            var file = await picker.PickSaveFileAsync();
            if (file == null) return;
            await File.WriteAllTextAsync(file.Path, ActivityLogView.MaskedExport(_actions, SearchBox.Text, NeedsAttentionOnly));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Warning(ex, "[activity] Could not export the activity log");
        }
    }

    private void OpenLogFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = App.Services.Config.LogPath;
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Warning(ex, "[activity] Could not open the log folder");
        }
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        ActivityLog.Shared.Clear();
        _selected = null;
        Reload();
    }
}
