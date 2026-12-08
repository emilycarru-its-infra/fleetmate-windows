using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FleetMate.Core.Services.Teams;

namespace FleetMate.Core.Teams;

/// <summary>
/// State of the Teams tab: the channel list and the scope chosen in it, the
/// search and its results, and the thread being read. The index is injected
/// as <see cref="ITeamsIndex"/> so the whole flow runs in tests against a
/// fake. Every call is cancelled when a newer one starts, so a slow answer
/// never replaces a newer one. Nothing here touches the UI: awaits resume on
/// the caller's context, which is the UI thread in the app.
/// </summary>
/// <remarks>
/// Browsing a channel's recent threads and following channels would sit
/// beside <see cref="SearchAsync"/> as further loads that fill
/// <see cref="Results"/>; the scope, thread and link handling are shared.
/// </remarks>
public sealed partial class TeamsViewModel : ObservableObject, IDisposable
{
    private readonly ITeamsIndex _index;
    private readonly string? _defaultTeam;
    private readonly string? _defaultChannels;
    private readonly string? _linkHosts;
    private readonly Func<DateTime> _today;

    private IReadOnlyList<TeamsChannel> _channels = Array.Empty<TeamsChannel>();
    private CancellationTokenSource? _channelsRequest;
    private CancellationTokenSource? _searchRequest;
    private CancellationTokenSource? _threadRequest;
    private bool _channelsLoaded;
    private bool _defaultsApplied;
    private bool _channelError;

    public TeamsViewModel(ITeamsIndex index, string? defaultTeam = null, string? defaultChannels = null,
        string? linkHosts = null, Func<DateTime>? today = null)
    {
        _index = index;
        _defaultTeam = defaultTeam;
        _defaultChannels = defaultChannels;
        _linkHosts = linkHosts;
        _today = today ?? (() => DateTime.Today);
        _statusText = index.IsConfigured ? TeamsPresentation.LoadingChannels : TeamsPresentation.NotConfigured;
    }

    public bool IsConfigured => _index.IsConfigured;

    public string NotConfiguredMessage => TeamsPresentation.NotConfigured;

    /// <summary>The channel list, rebuilt each time the directory loads.</summary>
    [ObservableProperty] private TeamsChannelTree _tree = new(Array.Empty<TeamsChannelNode>(), TeamsScope.All);

    [ObservableProperty] private TeamsScope _scope = TeamsScope.All;
    [ObservableProperty] private string _channelSummary = "";
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private string _person = "";
    [ObservableProperty] private TeamsPeriod _period = TeamsPeriod.AnyTime;
    [ObservableProperty] private string _statusText;
    [ObservableProperty] private bool _canRetry;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _hasSearched;

    public ObservableCollection<TeamsResultRow> Results { get; } = new();

    [ObservableProperty] private TeamsResultRow? _selectedResult;
    [ObservableProperty] private TeamsThreadView? _thread;
    [ObservableProperty] private string _threadStatus = "";
    [ObservableProperty] private Uri? _safeLink;

    public bool HasThread => SelectedResult != null;

    public bool CanSearch => IsConfigured && !string.IsNullOrWhiteSpace(Query);

    partial void OnQueryChanged(string value) => OnPropertyChanged(nameof(CanSearch));

    partial void OnSelectedResultChanged(TeamsResultRow? value) => OnPropertyChanged(nameof(HasThread));

    /// <summary>The thread is on its way.</summary>
    public bool IsThreadLoading => ThreadStatus == TeamsPresentation.LoadingThread;

    /// <summary>The thread could not be read; <see cref="ThreadStatus"/> says why.</summary>
    public bool IsThreadFailed => ThreadStatus.Length > 0 && !IsThreadLoading;

    partial void OnThreadStatusChanged(string value)
    {
        OnPropertyChanged(nameof(IsThreadLoading));
        OnPropertyChanged(nameof(IsThreadFailed));
    }

    // MARK: - Channels

    /// <summary>Load the channel directory and pick the opening scope. A tab that is not configured says so and loads nothing.</summary>
    public async Task LoadChannelsAsync()
    {
        if (!IsConfigured)
        {
            StatusText = TeamsPresentation.NotConfigured;
            return;
        }
        _channelsRequest?.Cancel();
        var request = _channelsRequest = new CancellationTokenSource();
        StatusText = TeamsPresentation.LoadingChannels;
        CanRetry = false;
        IsBusy = true;
        try
        {
            var response = await _index.GetChannelsAsync(request.Token);
            if (request.IsCancellationRequested) return;
            _channels = response.Channels;
            _channelsLoaded = true;
            _channelError = false;
            var tree = TeamsPresentation.BuildChannelTree(_channels, _defaultTeam, _defaultChannels, Scope, _defaultsApplied);
            _defaultsApplied = true;
            Scope = tree.Initial;
            Tree = tree;
            ShowScope();
            if (_channels.Count == 0) ChannelSummary = TeamsPresentation.NoChannels;
            if (!HasSearched) StatusText = TeamsPresentation.SearchGuidance;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested) return;
            _channelError = true;
            StatusText = TeamsPresentation.ChannelsFailed(ex);
            CanRetry = true;
        }
        finally
        {
            if (!request.IsCancellationRequested) IsBusy = false;
        }
    }

    public bool ChannelsLoaded => _channelsLoaded;

    /// <summary>The scope the person chose in the channel list. Searches again when a search is already showing.</summary>
    public async Task ChooseScopeAsync(TeamsScope scope)
    {
        if (scope == Scope) return;
        Scope = scope;
        ShowScope();
        if (HasSearched && !string.IsNullOrWhiteSpace(Query)) await SearchAsync();
    }

    private void ShowScope()
    {
        if (TeamsPresentation.ScopeSummary(_channels, Scope) is { } summary) ChannelSummary = summary;
    }

    // MARK: - Search

    public async Task SearchAsync()
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(Query)) return;
        _searchRequest?.Cancel();
        _threadRequest?.Cancel();
        var request = _searchRequest = new CancellationTokenSource();
        var query = TeamsPresentation.BuildQuery(Query, Scope, Person, Period, _today());
        HasSearched = true;
        _channelError = false;
        ClearThread();
        Results.Clear();
        StatusText = TeamsPresentation.Searching;
        CanRetry = false;
        IsBusy = true;
        try
        {
            var response = await _index.SearchAsync(query, request.Token);
            if (request.IsCancellationRequested) return;
            foreach (var hit in response.Results) Results.Add(new TeamsResultRow(hit));
            StatusText = TeamsPresentation.SearchStatus(response);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested) return;
            StatusText = TeamsPresentation.SearchFailed(ex);
            CanRetry = true;
        }
        finally
        {
            if (!request.IsCancellationRequested) IsBusy = false;
        }
    }

    /// <summary>Retry whatever failed last: the channel list, or else the search.</summary>
    public Task RetryAsync() => _channelError ? LoadChannelsAsync() : SearchAsync();

    /// <summary>Back to the opening view: no search, no thread.</summary>
    public void ResetSearch()
    {
        _searchRequest?.Cancel();
        _threadRequest?.Cancel();
        ClearThread();
        Results.Clear();
        Query = "";
        Person = "";
        Period = TeamsPeriod.AnyTime;
        HasSearched = false;
        CanRetry = false;
        IsBusy = false;
        if (_channelsLoaded) StatusText = TeamsPresentation.SearchGuidance;
    }

    // MARK: - Thread

    /// <summary>Read <paramref name="row"/>'s thread; null closes the thread.</summary>
    public async Task OpenThreadAsync(TeamsResultRow? row)
    {
        _threadRequest?.Cancel();
        if (row == null)
        {
            ClearThread();
            return;
        }
        var hit = row.Hit;
        var request = _threadRequest = new CancellationTokenSource();
        SelectedResult = row;
        Thread = null;
        SafeLink = TeamsPresentation.SafeLink(hit.WebUrl, _linkHosts);
        ThreadStatus = TeamsPresentation.LoadingThread;
        try
        {
            var thread = await _index.GetThreadAsync(hit.ThreadId, hit.ChannelId, request.Token);
            if (request.IsCancellationRequested) return;
            Thread = TeamsPresentation.Thread(thread);
            ThreadStatus = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested) ThreadStatus = TeamsPresentation.ThreadFailed(ex);
        }
    }

    public void CloseThread()
    {
        _threadRequest?.Cancel();
        ClearThread();
    }

    private void ClearThread()
    {
        SelectedResult = null;
        Thread = null;
        ThreadStatus = "";
        SafeLink = null;
    }

    public void Dispose()
    {
        _channelsRequest?.Cancel();
        _searchRequest?.Cancel();
        _threadRequest?.Cancel();
    }
}
