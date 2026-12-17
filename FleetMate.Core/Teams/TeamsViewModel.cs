using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FleetMate.Core.Services.Teams;

namespace FleetMate.Core.Teams;

/// <summary>
/// State of the Teams tab: the channel list and the scope chosen in it, the
/// threads browsed, followed or searched for, the saved library, and the
/// thread being read. The index is injected as <see cref="ITeamsIndex"/> and
/// the library's file as <see cref="ITeamsLibraryStore"/>, so the whole flow
/// runs in tests against fakes. Every call is cancelled when a newer one
/// starts, so a slow answer never replaces a newer one. Nothing here touches
/// the UI: awaits resume on the caller's context, which is the UI thread in
/// the app.
/// </summary>
/// <remarks>
/// Choosing a team or channel lists its recent threads at once; the toolbar
/// search narrows that to matching threads. Following lists the followed
/// channels' threads together. Saved Threads and its collections come from
/// the local library, not the service, though a saved thread is shown only
/// while its channel is still in the directory the service returned.
/// </remarks>
public sealed partial class TeamsViewModel : ObservableObject, IDisposable
{
    /// <summary>Threads asked for at a time when browsing or following.</summary>
    public const int PageSize = 30;

    private readonly ITeamsIndex _index;
    private readonly string? _defaultTeam;
    private readonly string? _defaultChannels;
    private readonly string? _linkHosts;
    private readonly Func<DateTime> _today;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<string, ITeamsLibraryStore>? _openLibrary;

    private IReadOnlyList<TeamsChannel> _channels = Array.Empty<TeamsChannel>();
    private CancellationTokenSource? _channelsRequest;
    private CancellationTokenSource? _searchRequest;
    private CancellationTokenSource? _threadRequest;
    private ITeamsLibraryStore? _library;
    private string? _libraryKey;
    private List<TeamsBookmark> _bookmarks = new();
    private HashSet<string> _followed = new(StringComparer.Ordinal);
    private int? _nextOffset;
    private string? _indexVersion;
    private bool _channelsLoaded;
    private bool _defaultsApplied;
    private bool _channelError;

    public TeamsViewModel(ITeamsIndex index, string? defaultTeam = null, string? defaultChannels = null,
        string? linkHosts = null, Func<DateTime>? today = null, Func<string, ITeamsLibraryStore>? openLibrary = null,
        Func<DateTimeOffset>? now = null)
    {
        _index = index;
        _defaultTeam = defaultTeam;
        _defaultChannels = defaultChannels;
        _linkHosts = linkHosts;
        _today = today ?? (() => DateTime.Today);
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _openLibrary = openLibrary;
        _statusText = index.IsConfigured ? TeamsPresentation.LoadingChannels : TeamsPresentation.NotConfigured;
    }

    public bool IsConfigured => _index.IsConfigured;

    public string NotConfiguredMessage => TeamsPresentation.NotConfigured;

    /// <summary>The channel list, rebuilt each time the directory or the library changes.</summary>
    [ObservableProperty] private TeamsChannelTree _tree = new(Array.Empty<TeamsChannelNode>(), TeamsScope.All);

    [ObservableProperty] private TeamsScope _scope = TeamsScope.All;
    [ObservableProperty] private string _channelSummary = "";
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private string _person = "";
    [ObservableProperty] private TeamsPeriod _period = TeamsPeriod.AnyTime;
    [ObservableProperty] private string _statusText;
    [ObservableProperty] private string _notice = "";
    [ObservableProperty] private bool _canRetry;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _hasSearched;
    [ObservableProperty] private bool _hasMore;

    /// <summary>Saved threads and follows can be changed: the library file was found and read.</summary>
    [ObservableProperty] private bool _canSave;

    /// <summary>Why the library could not be read or written; empty when it is fine.</summary>
    [ObservableProperty] private string _libraryStatus = "";

    public ObservableCollection<TeamsResultRow> Results { get; } = new();

    /// <summary>The saved threads the current scope and filter show.</summary>
    public ObservableCollection<TeamsSavedRow> SavedRows { get; } = new();

    [ObservableProperty] private TeamsResultRow? _selectedResult;
    [ObservableProperty] private TeamsThreadView? _thread;
    [ObservableProperty] private string _threadStatus = "";
    [ObservableProperty] private Uri? _safeLink;

    public bool HasThread => SelectedResult != null;

    /// <summary>The scope is the saved threads or one collection, filtered by the toolbar text rather than searched.</summary>
    public bool IsLibraryView => Scope.IsLibrary;

    public bool IsFollowingView => Scope.Kind == TeamsScopeKind.Following;

    /// <summary>Nothing has been listed yet, so the page says how to start.</summary>
    public bool ShowGuidance => !IsLibraryView && !HasSearched;

    /// <summary>Threads are listed (from a browse, the followed feed or a search).</summary>
    public bool ShowResults => !IsLibraryView && HasSearched;

    public bool CanSearch => IsConfigured && !IsLibraryView && (IsFollowingView || !string.IsNullOrWhiteSpace(Query));

    public bool HasNotice => Notice.Length > 0;

    public bool HasLibraryProblem => LibraryStatus.Length > 0;

    public bool IsSearchActive => HasSearched && !string.IsNullOrWhiteSpace(Query) && !IsFollowingView;

    partial void OnQueryChanged(string value)
    {
        OnPropertyChanged(nameof(CanSearch));
        if (IsLibraryView) RefreshSaved();
    }

    partial void OnScopeChanged(TeamsScope value)
    {
        OnPropertyChanged(nameof(IsLibraryView));
        OnPropertyChanged(nameof(IsFollowingView));
        OnPropertyChanged(nameof(ShowGuidance));
        OnPropertyChanged(nameof(ShowResults));
        OnPropertyChanged(nameof(CanSearch));
        OnPropertyChanged(nameof(CurrentChannel));
        OnPropertyChanged(nameof(HasCurrentChannel));
        OnPropertyChanged(nameof(IsCurrentChannelFollowed));
    }

    partial void OnHasSearchedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowGuidance));
        OnPropertyChanged(nameof(ShowResults));
    }

    partial void OnNoticeChanged(string value) => OnPropertyChanged(nameof(HasNotice));

    partial void OnLibraryStatusChanged(string value) => OnPropertyChanged(nameof(HasLibraryProblem));

    partial void OnSelectedResultChanged(TeamsResultRow? value)
    {
        OnPropertyChanged(nameof(HasThread));
        OnPropertyChanged(nameof(SelectedBookmark));
        OnPropertyChanged(nameof(IsSelectedSaved));
    }

    /// <summary>The thread is on its way.</summary>
    public bool IsThreadLoading => ThreadStatus == TeamsPresentation.LoadingThread;

    /// <summary>The thread could not be read; <see cref="ThreadStatus"/> says why.</summary>
    public bool IsThreadFailed => ThreadStatus.Length > 0 && !IsThreadLoading;

    partial void OnThreadStatusChanged(string value)
    {
        OnPropertyChanged(nameof(IsThreadLoading));
        OnPropertyChanged(nameof(IsThreadFailed));
    }

    // MARK: - Library state

    /// <summary>The channel the scope is, when it is one channel: the one the Follow button belongs to.</summary>
    public TeamsChannel? CurrentChannel =>
        Scope is { Kind: TeamsScopeKind.Channels, Channel: { } id } ? _channels.FirstOrDefault(c => c.ChannelId == id) : null;

    /// <summary>Whether the scope is one channel, so there is something to follow.</summary>
    public bool HasCurrentChannel => CurrentChannel != null;

    public bool IsCurrentChannelFollowed => CurrentChannel is { } c && _followed.Contains(c.ChannelId);

    public int FollowedCount => _followed.Count;

    public bool IsFollowed(string channelId) => _followed.Contains(channelId);

    /// <summary>Saved threads whose channel is still in the directory the service returned.</summary>
    public IReadOnlyList<TeamsBookmark> AuthorizedBookmarks
    {
        get
        {
            var allowed = _channels.Select(c => c.ChannelId).ToHashSet(StringComparer.Ordinal);
            return _bookmarks.Where(b => allowed.Contains(b.ChannelId)).ToList();
        }
    }

    /// <summary>The collections of the saved threads, by name; the default collection (no name) is not listed.</summary>
    public IReadOnlyList<string> Collections => TeamsLibraryRules.Collections(AuthorizedBookmarks);

    public TeamsBookmark? BookmarkFor(TeamsSearchHit hit) => _bookmarks.FirstOrDefault(b => b.Key == hit.Key);

    public TeamsBookmark? SelectedBookmark => SelectedResult is { } row ? BookmarkFor(row.Hit) : null;

    public bool IsSelectedSaved => SelectedBookmark != null;

    private TeamsLibrarySummary Summary()
    {
        var authorized = AuthorizedBookmarks;
        return new TeamsLibrarySummary(_followed.ToHashSet(StringComparer.Ordinal), authorized.Count, TeamsLibraryRules.Collections(authorized));
    }

    /// <summary>Read the person's follows and saved threads. A failure leaves them empty, read-only, and says why.</summary>
    private async Task LoadLibraryAsync(CancellationToken ct)
    {
        _library = null;
        _libraryKey = null;
        _bookmarks = new();
        _followed = new(StringComparer.Ordinal);
        CanSave = false;
        if (_openLibrary == null) return;
        try
        {
            var key = await _index.AccountKeyAsync(ct);
            if (ct.IsCancellationRequested) return;
            var store = _openLibrary(key);
            _bookmarks = store.Load().ToList();
            _followed = store.LoadFollowing().ToHashSet(StringComparer.Ordinal);
            _library = store;
            _libraryKey = key;
            LibraryStatus = "";
            CanSave = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) LibraryStatus = TeamsPresentation.LibraryFailed(ex);
        }
    }

    /// <summary>Read the library again after it could not be read.</summary>
    public async Task RetryLibraryAsync()
    {
        await LoadLibraryAsync(CancellationToken.None);
        LibraryChanged();
    }

    /// <summary>The channel list and saved rows follow the library; a collection that no longer exists falls back to Saved Threads.</summary>
    private void LibraryChanged()
    {
        if (!_channelsLoaded) return;
        var tree = TeamsPresentation.BuildChannelTree(_channels, _defaultTeam, _defaultChannels, Scope, true, Summary());
        if (tree.Initial != Scope) Scope = tree.Initial;
        Tree = tree;
        OnPropertyChanged(nameof(CurrentChannel));
        OnPropertyChanged(nameof(HasCurrentChannel));
        OnPropertyChanged(nameof(IsCurrentChannelFollowed));
        OnPropertyChanged(nameof(FollowedCount));
        OnPropertyChanged(nameof(Collections));
        OnPropertyChanged(nameof(SelectedBookmark));
        OnPropertyChanged(nameof(IsSelectedSaved));
        RefreshSaved();
    }

    private void RefreshSaved()
    {
        var visible = TeamsLibraryRules.Visible(AuthorizedBookmarks, Scope.Kind == TeamsScopeKind.Collection ? Scope.Collection : null, Query);
        SavedRows.Clear();
        foreach (var bookmark in visible) SavedRows.Add(new TeamsSavedRow(bookmark));
        if (IsLibraryView) StatusText = TeamsPresentation.SavedStatus(SavedRows.Count, !string.IsNullOrWhiteSpace(Query));
    }

    /// <summary>
    /// Whether the account the library was opened for is still the one signed in. When it is not, the
    /// first account's follows and saved threads are dropped and nothing is written for the second.
    /// </summary>
    private async Task<bool> LibraryStillYoursAsync()
    {
        if (_library == null || _libraryKey == null) return false;
        try
        {
            if (await _index.AccountKeyAsync(CancellationToken.None) == _libraryKey) return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
        DropLibrary(TeamsSearchException.AccountChanged().Message);
        return false;
    }

    /// <summary>The sign-in changed under an open tab: forget what was loaded for the first account.</summary>
    private void DropLibrary(string reason)
    {
        _library = null;
        _libraryKey = null;
        _bookmarks = new();
        _followed = new(StringComparer.Ordinal);
        _channels = Array.Empty<TeamsChannel>();
        CanSave = false;
        LibraryStatus = reason;
        Results.Clear();
        HasMore = false;
        _nextOffset = null;
        CloseThread();
        LibraryChanged();
    }

    /// <summary>True when <paramref name="ex"/> says the account changed, after which the library and listing are dropped.</summary>
    private bool HandleAccountChange(Exception ex)
    {
        if (ex is not TeamsSearchException { Failure: TeamsSearchFailure.AccountChanged }) return false;
        DropLibrary(ex.Message);
        return true;
    }

    /// <summary>Save <paramref name="hit"/> under a name and collection, or change the name or collection it has. Null on success, else what went wrong.</summary>
    public async Task<string?> SaveBookmarkAsync(TeamsSearchHit hit, string title, string collection)
    {
        if (_library == null) return "Saved threads are not available right now.";
        if (TeamsText.OneLine(title).Length == 0) return "Give the thread a name.";
        if (!await LibraryStillYoursAsync()) return LibraryStatus;
        try
        {
            var updated = _bookmarks.Where(b => b.Key != hit.Key).ToList();
            updated.Add(TeamsBookmark.From(hit, title, collection, _now()));
            _library.Save(updated);
            _bookmarks = updated;
            LibraryStatus = "";
            LibraryChanged();
            return null;
        }
        catch (TeamsLibraryException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Take a thread out of the library. Null on success, else what went wrong.</summary>
    public async Task<string?> RemoveBookmarkAsync(TeamsBookmark bookmark)
    {
        if (_library == null) return "Saved threads are not available right now.";
        if (!await LibraryStillYoursAsync()) return LibraryStatus;
        try
        {
            var updated = _bookmarks.Where(b => b.Key != bookmark.Key).ToList();
            _library.Save(updated);
            _bookmarks = updated;
            LibraryStatus = "";
            LibraryChanged();
            return null;
        }
        catch (TeamsLibraryException ex)
        {
            LibraryStatus = ex.Message;
            return ex.Message;
        }
    }

    /// <summary>Follow a channel that is not followed, or unfollow one that is. Null on success, else what went wrong.</summary>
    public async Task<string?> ToggleFollowAsync(string channelId)
    {
        if (_library == null) return "Following is not available right now.";
        if (!await LibraryStillYoursAsync()) return LibraryStatus;
        var updated = _followed.ToHashSet(StringComparer.Ordinal);
        if (!updated.Remove(channelId)) updated.Add(channelId);
        if (updated.Count > TeamsLibraryStore.MaxFollowed) return "You can follow up to 500 channels.";
        try
        {
            _library.SaveFollowing(updated.OrderBy(id => id, StringComparer.Ordinal).ToList());
        }
        catch (TeamsLibraryException ex)
        {
            LibraryStatus = ex.Message;
            return ex.Message;
        }
        _followed = updated;
        LibraryStatus = "";
        LibraryChanged();
        if (IsFollowingView) await BrowseAsync(loadMore: false);
        return null;
    }

    // MARK: - Channels

    /// <summary>Load the channel directory and the library, and pick the opening scope. A tab that is not configured says so and loads nothing.</summary>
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
        var loaded = false;
        try
        {
            // Reloading on purpose is how a changed sign-in is accepted: everything is read again for whoever is signed in now.
            _index.ForgetAccount();
            var previousKey = _libraryKey;
            var response = await _index.GetChannelsAsync(request.Token);
            if (request.IsCancellationRequested) return;
            _channels = response.Channels;
            await LoadLibraryAsync(request.Token);
            if (request.IsCancellationRequested) return;
            if (previousKey != null && previousKey != _libraryKey)
            {
                Results.Clear();
                HasMore = false;
                _nextOffset = null;
                CloseThread();
                if (Scope.Kind != TeamsScopeKind.Channels || Scope.IsBrowsable) Scope = TeamsScope.All;
                HasSearched = false;
            }
            _channelsLoaded = true;
            _channelError = false;
            var tree = TeamsPresentation.BuildChannelTree(_channels, _defaultTeam, _defaultChannels, Scope, _defaultsApplied, Summary());
            _defaultsApplied = true;
            Scope = tree.Initial;
            Tree = tree;
            RefreshSaved();
            ShowScope();
            if (_channels.Count == 0) ChannelSummary = TeamsPresentation.NoChannels;
            if (!HasSearched) StatusText = TeamsPresentation.SearchGuidance;
            loaded = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested) return;
            if (HandleAccountChange(ex)) { StatusText = TeamsPresentation.ChannelsFailed(ex); CanRetry = true; _channelError = true; return; }
            _channelError = true;
            StatusText = TeamsPresentation.ChannelsFailed(ex);
            CanRetry = true;
        }
        finally
        {
            if (!request.IsCancellationRequested) IsBusy = false;
        }
        if (loaded && Scope != TeamsScope.All) await ShowScopeContentAsync();
    }

    public bool ChannelsLoaded => _channelsLoaded;

    /// <summary>The scope the person chose in the channel list: lists its threads, or searches again when a search is showing.</summary>
    public async Task ChooseScopeAsync(TeamsScope scope)
    {
        if (scope == Scope) return;
        Scope = scope;
        ShowScope();
        await ShowScopeContentAsync();
    }

    private void ShowScope()
    {
        if (TeamsPresentation.ScopeSummary(_channels, Scope) is { } summary) ChannelSummary = summary;
    }

    /// <summary>Fill the results for the scope just chosen.</summary>
    private async Task ShowScopeContentAsync()
    {
        CloseThread();
        Notice = "";
        if (Scope.IsLibrary)
        {
            _searchRequest?.Cancel();
            IsBusy = false;
            CanRetry = false;
            RefreshSaved();
            return;
        }
        var text = !string.IsNullOrWhiteSpace(Query);
        if (IsFollowingView || Scope.IsBrowsable && !text) await BrowseAsync(loadMore: false);
        else if (text && (Scope.IsBrowsable || HasSearched)) await SearchAsync();
        else if (HasSearched) ShowOpeningView();
    }

    private void ShowOpeningView()
    {
        _searchRequest?.Cancel();
        Results.Clear();
        HasSearched = false;
        HasMore = false;
        _nextOffset = null;
        IsBusy = false;
        CanRetry = false;
        if (_channelsLoaded) StatusText = TeamsPresentation.SearchGuidance;
    }

    // MARK: - Browse, follow and search

    /// <summary>
    /// With text, search the scope (the first 100 matches, no paging). With none, the followed feed or the
    /// team's or channel's recent threads are listed instead; see <see cref="BrowseAsync"/>.
    /// </summary>
    public async Task SearchAsync()
    {
        if (!IsConfigured || IsLibraryView) return;
        if (IsFollowingView || string.IsNullOrWhiteSpace(Query) && Scope.IsBrowsable && HasSearched)
        {
            await BrowseAsync(loadMore: false);
            return;
        }
        if (string.IsNullOrWhiteSpace(Query)) return;
        _searchRequest?.Cancel();
        _threadRequest?.Cancel();
        var request = _searchRequest = new CancellationTokenSource();
        var query = TeamsPresentation.BuildQuery(Query, Scope, Person, Period, _today());
        HasSearched = true;
        HasMore = false;
        _nextOffset = null;
        _channelError = false;
        Notice = "";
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
            HandleAccountChange(ex);
            StatusText = TeamsPresentation.SearchFailed(ex);
            CanRetry = true;
        }
        finally
        {
            if (!request.IsCancellationRequested) IsBusy = false;
        }
    }

    /// <summary>
    /// List the followed channels' threads together (with the toolbar text, when there is some) or the
    /// team's or channel's recent threads, newest activity first, <see cref="PageSize"/> at a time.
    /// <paramref name="loadMore"/> asks for the next page; if the index was rebuilt since the first page, the
    /// list starts again from the top instead, with a notice saying so.
    /// </summary>
    public async Task BrowseAsync(bool loadMore)
    {
        if (!IsConfigured || IsLibraryView) return;
        var following = IsFollowingView;
        if (!following && !Scope.IsBrowsable) return;
        _searchRequest?.Cancel();
        var request = _searchRequest = new CancellationTokenSource();
        if (!loadMore)
        {
            _threadRequest?.Cancel();
            ClearThread();
            Results.Clear();
            HasMore = false;
            _nextOffset = null;
            _indexVersion = null;
            Notice = "";
        }
        HasSearched = true;
        _channelError = false;
        CanRetry = false;
        if (following && _followed.Count == 0)
        {
            StatusText = TeamsPresentation.FollowGuidance;
            IsBusy = false;
            return;
        }
        StatusText = TeamsPresentation.LoadingPosts;
        IsBusy = true;
        var since = TeamsPresentation.Since(Period, _today());
        var author = string.IsNullOrWhiteSpace(Person) ? null : Person.Trim();
        var text = Query.Trim();
        var offset = loadMore ? _nextOffset ?? 0 : 0;
        var previousVersion = _indexVersion;
        try
        {
            var page = following
                ? await _index.FollowedFeedAsync(_followed.OrderBy(id => id, StringComparer.Ordinal).ToList(), text, author, since, PageSize, offset, request.Token)
                : await _index.BrowseAsync(Scope.Team, Scope.Channel, author, since, PageSize, offset, request.Token);
            if (request.IsCancellationRequested) return;
            if (loadMore && previousVersion != null && previousVersion != page.IndexVersion)
            {
                await BrowseAsync(loadMore: false);
                Notice = TeamsPresentation.IndexRefreshed;
                return;
            }
            var known = Results.Select(r => r.Hit.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var hit in page.Results)
                if (known.Add(hit.Key)) Results.Add(new TeamsResultRow(hit));
            _nextOffset = page.NextOffset;
            HasMore = page.NextOffset != null;
            _indexVersion = page.IndexVersion;
            StatusText = TeamsPresentation.BrowseStatus(page, Results.Count, following ? _followed.Count : null);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested) return;
            HandleAccountChange(ex);
            if (ex is TeamsSearchException { Failure: TeamsSearchFailure.Unauthorized or TeamsSearchFailure.Forbidden
                    or TeamsSearchFailure.PurposeNotGranted or TeamsSearchFailure.MembershipUnavailable })
            {
                Results.Clear();
                HasMore = false;
                _nextOffset = null;
                ClearThread();
            }
            StatusText = ex is TeamsSearchException { Failure: TeamsSearchFailure.NotFound } && !following
                ? TeamsPresentation.BrowsingUnavailable
                : TeamsPresentation.SearchFailed(ex);
            CanRetry = true;
        }
        finally
        {
            if (!request.IsCancellationRequested) IsBusy = false;
        }
    }

    /// <summary>The next page of the threads being browsed or followed.</summary>
    public async Task LoadMoreAsync()
    {
        if (_nextOffset == null || IsBusy) return;
        await BrowseAsync(loadMore: true);
    }

    /// <summary>Retry whatever failed last: the channel list, the listing, or else the search.</summary>
    public Task RetryAsync()
    {
        if (_channelError) return LoadChannelsAsync();
        return IsFollowingView || string.IsNullOrWhiteSpace(Query) && Scope.IsBrowsable ? BrowseAsync(loadMore: false) : SearchAsync();
    }

    /// <summary>Back to the opening view: no search, no listing, no thread.</summary>
    public void ResetSearch()
    {
        _threadRequest?.Cancel();
        ClearThread();
        Results.Clear();
        Query = "";
        Person = "";
        Period = TeamsPeriod.AnyTime;
        Notice = "";
        _searchRequest?.Cancel();
        HasSearched = false;
        HasMore = false;
        _nextOffset = null;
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
            Thread = TeamsPresentation.Thread(thread, _linkHosts);
            ThreadStatus = "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested) return;
            ThreadStatus = TeamsPresentation.ThreadFailed(ex);
            HandleAccountChange(ex);
        }
    }

    /// <summary>Open a saved thread: its conversation is fetched again, so what is read is never older than the service's.</summary>
    public Task OpenSavedAsync(TeamsSavedRow row) => OpenThreadAsync(new TeamsResultRow(row.Bookmark.Reference));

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

    /// <summary>The text Copy Preview puts on the clipboard for a result.</summary>
    public string PreviewText(TeamsResultRow row) => TeamsThreadCopy.Preview(row.Hit, TeamsLinkPolicy.Hosts(_linkHosts));

    public void Dispose()
    {
        _channelsRequest?.Cancel();
        _searchRequest?.Cancel();
        _threadRequest?.Cancel();
    }
}
