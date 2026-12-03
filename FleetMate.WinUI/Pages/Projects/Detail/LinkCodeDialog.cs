using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Serilog;

namespace FleetMate.WinUI.Pages.Projects.Detail;

/// <summary>
/// Link to Code (macOS linkCodePopover): pick a repository, then a branch,
/// commit or pull request, and link it to the work item. Enter in the search
/// box looks up a pasted commit SHA that is not in the recent list. With no
/// service (demo mode) it lists made-up repositories and refuses the link.
/// <see cref="LinkCodeDialog"/> hosts the form, and so does the QA capture,
/// which cannot render a dialog.
/// </summary>
public sealed class LinkCodeForm : UserControl
{
    private readonly AzureDevOpsService? _service;
    private readonly WorkItemDetail _item;
    private readonly ComboBox _repos = new() { Header = "Repository", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly SelectorBar _kinds = new();
    private readonly TextBox _search = new() { PlaceholderText = "Search" };
    private readonly ListView _list = new() { Height = 280, SelectionMode = ListViewSelectionMode.Single };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Style = DetailUi.Style("CaptionTextBlockStyle") };
    private List<CodeLinkCandidate> _candidates = new();
    private List<DevOpsRepository> _repositories = new();
    private string _kind = "branch";
    private int _loadToken;

    public LinkCodeForm(AzureDevOpsService? service, WorkItemDetail item)
    {
        _service = service;
        _item = item;
        AutomationProperties.SetAutomationId(this, "ProjectsLinkCodeForm");
        AutomationProperties.SetAutomationId(_repos, "LinkCodeRepository");
        AutomationProperties.SetAutomationId(_search, "LinkCodeSearch");
        AutomationProperties.SetName(_search, "Search");
        AutomationProperties.SetAutomationId(_list, "LinkCodeList");
        AutomationProperties.SetName(_list, "Branches, commits or pull requests");
        AutomationProperties.SetAutomationId(_kinds, "LinkCodeKind");
        AutomationProperties.SetName(_status, "Link to Code status");
        AutomationProperties.SetLiveSetting(_status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);

        foreach (var (kind, label) in new[] { ("branch", "Branch"), ("commit", "Commit"), ("pr", "Pull Request") })
            _kinds.Items.Add(new SelectorBarItem { Text = label, Tag = kind });
        _kinds.SelectedItem = _kinds.Items[0];
        _kinds.SelectionChanged += async (_, _) =>
        {
            if (_kinds.SelectedItem?.Tag is not string kind || kind == _kind) return;
            _kind = kind;
            _search.Text = "";
            await LoadAsync();
        };

        _repos.SelectionChanged += async (_, _) => { _search.Text = ""; await LoadAsync(); };
        _search.TextChanged += (_, _) => Filter();
        _search.KeyDown += async (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            await LookupShaAsync();
        };
        _list.SelectionChanged += (_, _) => CanLinkChanged?.Invoke(this, EventArgs.Empty);

        Content = new StackPanel
        {
            Spacing = 10,
            Width = 460,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children = { _repos, _kinds, _search, _list, _status },
        };
    }

    public bool CanLink => _list.SelectedItem != null;

    public event EventHandler? CanLinkChanged;

    public string StatusText => _status.Text;

    private DevOpsRepository? Repo => (_repos.SelectedItem as ComboBoxItem)?.Tag as DevOpsRepository;

    /// <summary>Load the repositories, then the first one's branches.</summary>
    public async Task LoadReposAsync()
    {
        _status.Text = "Loading repositories…";
        try
        {
            _repositories = _service == null
                ? TaskDetailDemoData.Repositories.ToList()
                : await _service.GetRepositoriesAsync(_item.Project);
            _repos.Items.Clear();
            foreach (var repository in _repositories) _repos.Items.Add(new ComboBoxItem { Content = repository.Name, Tag = repository });
            _status.Text = _repositories.Count == 0 ? "No repositories found." : "";
            if (_repositories.Count > 0) _repos.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] Link to Code repositories");
            _status.Text = "Could not load repositories: " + ex.Message;
        }
    }

    private async Task LoadAsync()
    {
        if (Repo is not { } repo) return;
        var token = ++_loadToken;
        _status.Text = "Loading…";
        _list.Items.Clear();
        try
        {
            List<CodeLinkCandidate> items;
            if (_service == null)
            {
                items = _kind switch
                {
                    "commit" => TaskDetailDemoData.Commits(),
                    "pr" => TaskDetailDemoData.PullRequests(),
                    _ => TaskDetailDemoData.Branches(),
                };
            }
            else
            {
                items = _kind switch
                {
                    "commit" => await _service.GetCommitsAsync(repo),
                    "pr" => await _service.GetRepositoryPullRequestsAsync(repo),
                    _ => await _service.GetBranchesAsync(repo),
                };
            }
            if (token != _loadToken) return;
            _candidates = items;
            _status.Text = "";
            Filter();
        }
        catch (Exception ex)
        {
            if (token != _loadToken) return;
            Log.Warning(ex, "[projects] Link to Code {Kind}", _kind);
            _status.Text = ex.Message;
        }
    }

    private void Filter()
    {
        var shown = CodeLinkRules.Matches(_candidates, _search.Text);
        var selected = (_list.SelectedItem as ListViewItem)?.Tag as CodeLinkCandidate;
        _list.Items.Clear();
        foreach (var candidate in shown)
        {
            var row = new StackPanel { Spacing = 0 };
            row.Children.Add(new TextBlock { Text = candidate.Title, TextTrimming = TextTrimming.CharacterEllipsis, Style = DetailUi.Style("BodyTextBlockStyle") });
            if (!string.IsNullOrEmpty(candidate.Detail))
                row.Children.Add(new TextBlock { Text = candidate.Detail, TextTrimming = TextTrimming.CharacterEllipsis, Style = DetailUi.Style("CaptionTextBlockStyle"), Foreground = DetailUi.Secondary });
            var item = new ListViewItem { Content = row, Tag = candidate };
            AutomationProperties.SetName(item, candidate.Title + (candidate.Detail is { Length: > 0 } d ? $", {d}" : ""));
            _list.Items.Add(item);
            if (selected != null && candidate.Key == selected.Key) _list.SelectedItem = item;
        }
        if (_status.Text.Length == 0 || _status.Text.StartsWith("No ", StringComparison.Ordinal))
            _status.Text = shown.Count > 0 ? "" : _search.Text.Length > 0 ? "No matches." : "Nothing found.";
    }

    /// <summary>A pasted SHA (or commit URL) that is not in the recent list.</summary>
    private async Task LookupShaAsync()
    {
        if (_kind != "commit" || Repo is not { } repo || _service == null || CodeLinkRules.ShaFromQuery(_search.Text) is not { } sha) return;
        if (_candidates.Any(c => c.Key.StartsWith(sha, StringComparison.OrdinalIgnoreCase))) return;
        _status.Text = "Looking up commit…";
        var commit = await _service.GetCommitAsync(repo, sha);
        if (commit == null)
        {
            _status.Text = $"Commit not found for {sha[..Math.Min(12, sha.Length)]}";
            return;
        }
        _candidates.Insert(0, commit);
        _status.Text = "";
        _search.Text = commit.Key;
    }

    /// <summary>Link the picked item; false keeps the dialog open with the reason in the status line.</summary>
    public async Task<bool> LinkAsync()
    {
        if (Repo is not { } repo || (_list.SelectedItem as ListViewItem)?.Tag is not CodeLinkCandidate c) return false;
        if (_service == null)
        {
            _status.Text = "Demo data can't be changed.";
            return false;
        }
        var (uri, name) = CodeLinkRules.Artifact(repo, c);
        _status.Text = "Linking…";
        var result = await _service.AddArtifactLinkAsync(_item.Id, uri, name);
        if (result.Success) return true;
        _status.Text = result.Error ?? "Could not link.";
        return false;
    }
}

/// <summary>The Link to Code dialog: <see cref="LinkCodeForm"/> with Link and Cancel.</summary>
public sealed class LinkCodeDialog : ContentDialog
{
    private readonly LinkCodeForm _form;

    public LinkCodeDialog(AzureDevOpsService? service, WorkItemDetail item)
    {
        _form = new LinkCodeForm(service, item);
        Title = $"Link to Code · #{item.Id}";
        PrimaryButtonText = "Link";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        IsPrimaryButtonEnabled = false;
        AutomationProperties.SetAutomationId(this, "ProjectsLinkCodeDialog");
        Content = _form;
        _form.CanLinkChanged += (_, _) => IsPrimaryButtonEnabled = _form.CanLink;
        PrimaryButtonClick += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            IsPrimaryButtonEnabled = false;
            try { e.Cancel = !await _form.LinkAsync(); }
            finally { deferral.Complete(); IsPrimaryButtonEnabled = _form.CanLink; }
        };
        Opened += async (_, _) => await _form.LoadReposAsync();
    }
}
