using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FleetMate.Core.Config;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Serilog;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// The Inbox: every comment of the last 90 days, on any ticket, that notified
/// the signed-in person. The scan is Core's <see cref="TicketInboxScanner"/>,
/// saved per person by <see cref="TicketInboxStore"/>; read marks are shared
/// with the other edition and with the background helper
/// (<see cref="InboxAgent"/>), which keeps scanning while the window is
/// closed, so this reads the saved inbox every minute and scans itself every
/// five while the sidebar shows. Unread is a dot on the Inbox button and a
/// bold row, never a count drawn on a button. Create and use on the UI thread.
/// </summary>
public sealed partial class TicketInboxViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ReloadInterval = TimeSpan.FromMinutes(1);

    private readonly DispatcherQueue _queue;
    private readonly DispatcherQueueTimer _passTimer;
    private readonly DispatcherQueueTimer _reloadTimer;
    private readonly DispatcherQueueTimer _readDebounce;
    private TicketInboxStore? _store;
    private string? _service;
    private IDisposable? _readWatcher;
    private TicketInboxPerson? _person;
    private TicketInboxState? _state;
    private CancellationTokenSource? _passCts;
    private Task? _pass;
    private Task _writeTail = Task.CompletedTask;
    private DateTime _lastPassUtc = DateTime.MinValue;
    private string? _error;
    private bool _scannedElsewhere;
    private bool _sidebarVisible;
    private bool _disposed;
    private bool _published;
    private int? _keepFeedId;
    private int? _expandedFeedId;

    /// <summary>Made once, by <see cref="InboxHost"/>.</summary>
    internal TicketInboxViewModel()
    {
        _queue = DispatcherQueue.GetForCurrentThread();
        _passTimer = _queue.CreateTimer();
        _passTimer.Interval = RefreshInterval;
        _passTimer.Tick += (_, _) => StartPass();
        _reloadTimer = _queue.CreateTimer();
        _reloadTimer.Interval = ReloadInterval;
        _reloadTimer.Tick += (_, _) => _ = ReloadFromDiskAsync();
        _readDebounce = _queue.CreateTimer();
        _readDebounce.Interval = TimeSpan.FromMilliseconds(150);
        _readDebounce.IsRepeating = false;
        _readDebounce.Tick += (_, _) => _ = ReloadReadMarksAsync();
        UserPreferences.Changed += OnPreferencesChanged;
        RenderAll();
        _published = true;
    }

    private static ShellServices Services => App.Services;

    private TdxService? Tdx => Services.Tdx;

    public ObservableCollection<InboxRowItem> Rows { get; } = new();

    [ObservableProperty]
    public partial string StatusText { get; private set; } = "";

    [ObservableProperty]
    public partial string EmptyText { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyVisibility))]
    public partial bool ShowsEmpty { get; private set; }

    public Visibility EmptyVisibility => ShowsEmpty ? Visibility.Visible : Visibility.Collapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotScanning), nameof(ScanningVisibility))]
    public partial bool IsScanning { get; private set; }

    public bool IsNotScanning => !IsScanning;

    public Visibility ScanningVisibility => IsScanning ? Visibility.Visible : Visibility.Collapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread), nameof(DotVisibility), nameof(ToolTip), nameof(IndicatorStatus), nameof(CanMarkAllRead))]
    public partial int UnreadCount { get; private set; }

    public bool HasUnread => UnreadCount > 0;

    public bool CanMarkAllRead => UnreadCount > 0;

    /// <summary>The list shows only unread comments (Unread Only, remembered with the Mac's key).</summary>
    public bool UnreadOnly { get; private set; } = UserPreferences.TicketsInboxUnreadOnly;

    public void SetUnreadOnly(bool on, bool persist = true)
    {
        if (UnreadOnly == on) return;
        UnreadOnly = on;
        _keepFeedId = null;
        if (persist) UserPreferences.SetTicketsInboxUnreadOnly(on);
        OnPropertyChanged(nameof(UnreadOnly));
        RenderItems();
    }

    /// <summary>The person has the unread indication switched on (Settings, Ticket Inbox badges).</summary>
    public bool IndicationEnabled =>
        UserPreferences.TicketsBadgesEnabled(Services.Config.TicketsBadgesEnabled);

    public Visibility DotVisibility => TicketInboxIndicator.ShowsDot(UnreadCount, IndicationEnabled) ? Visibility.Visible : Visibility.Collapsed;

    public string ToolTip => TicketInboxIndicator.ToolTip(UnreadCount, IndicationEnabled, withShortcut: true);

    public string IndicatorStatus => TicketInboxIndicator.Status(UnreadCount, IndicationEnabled);

    private void OnPreferencesChanged() => _queue.TryEnqueue(() =>
    {
        OnPropertyChanged(nameof(DotVisibility));
        OnPropertyChanged(nameof(ToolTip));
        OnPropertyChanged(nameof(IndicatorStatus));
    });

    // MARK: - Who it is for

    /// <summary>The signed-in person was found, changed or lost: load their saved inbox and scan.</summary>
    public void SetPerson(TdxPerson? me)
    {
        if (_disposed) return;
        if (Services.DemoMode)
        {
            if (_state != null) return;
            _person = new TicketInboxPerson(Guid.Empty, null, null);
            _state = DemoTicketInbox.State();
            RenderAll();
            return;
        }

        var person = Tdx != null && me?.Uid is { } uid && uid != Guid.Empty
            ? new TicketInboxPerson(uid, me.FullName ?? me.DisplayName, me.PrimaryEmail)
            : null;
        var service = person == null ? null : Tdx?.InboxServiceUrl;
        if (person?.Uid == _person?.Uid && service == _service) return;

        _readWatcher?.Dispose();
        _readWatcher = null;
        _service = service;
        _store = service == null ? null : new TicketInboxStore(serviceUrl: service,
            legacyServiceKey: Tdx?.IsSsoAuthenticated == true ? Services.Config.TicketInboxLegacyServiceKey : null);
        CancelPass();
        _person = person;
        _state = person == null ? null : new TicketInboxState();
        if (person != null && _store != null)
        {
            var watched = _store;
            _readWatcher = watched.WatchRead(person.Uid, () => _queue.TryEnqueue(() =>
            {
                if (person.Uid != _person?.Uid || service != _service) return;
                _readDebounce.Stop();
                _readDebounce.Start();
            }));
        }
        _lastPassUtc = DateTime.MinValue;
        _error = null;
        _scannedElsewhere = false;
        RenderAll();

        if (person == null) _reloadTimer.Stop(); else _reloadTimer.Start();
        // Scan silently from launch, whichever view is showing.
        StartPass();
        UpdateTimer();
    }

    /// <summary>The sidebar opened or closed; the Inbox itself runs for the life of the app, so this only freshens the status line.</summary>
    public void SetSidebarVisible(bool visible)
    {
        _sidebarVisible = visible;
        if (visible) RenderStatus();
    }

    private void UpdateTimer()
    {
        if (_person == null || Services.DemoMode)
        {
            _passTimer.Stop();
            return;
        }
        _passTimer.Start();
        if (DateTime.UtcNow - _lastPassUtc >= RefreshInterval) StartPass();
    }

    /// <summary>
    /// Stop: no person, no scanning, no timers, and the count is cleared. The
    /// app does this when the person is lost, the Tickets module is switched off
    /// or the services are replaced by one that has no TeamDynamix.
    /// </summary>
    public void Stop()
    {
        _readWatcher?.Dispose();
        _readWatcher = null;
        CancelPass();
        _store = null;
        _service = null;
        _person = null;
        _state = null;
        _error = null;
        _scannedElsewhere = false;
        _reloadTimer.Stop();
        _passTimer.Stop();
        RenderAll();
    }

    /// <summary>Follow replaced services: forget what was bound to the old ones and start again for <paramref name="me"/>, or stop when there is none.</summary>
    public void Rebind(TdxPerson? me)
    {
        if (me == null) { Stop(); return; }
        _person = null;
        _service = null;
        SetPerson(me);
    }

    /// <summary>The window came back: pick up what the helper found meanwhile.</summary>
    public void Activated() => _ = ReloadFromDiskAsync();

    // MARK: - Scanning

    public void Refresh() => StartPass();

    private void CancelPass()
    {
        _passCts?.Cancel();
        _passCts = null;
        _pass = null;
    }

    private void StartPass()
    {
        if (Services.DemoMode || _pass is { IsCompleted: false }) return;
        if (Tdx == null || _person is not { } person || _store is not { } store)
        {
            RenderAll();
            return;
        }
        var cts = _passCts = new CancellationTokenSource();
        _pass = RunPassAsync(person, store, cts);
    }

    private async Task RunPassAsync(TicketInboxPerson person, TicketInboxStore store, CancellationTokenSource cts)
    {
        var service = Tdx!;
        var account = service.AuthenticatedUserId;
        TicketInboxState? state = null;
        var progress = new Progress<TicketInboxProgress>(p =>
        {
            if (cts.IsCancellationRequested) return;
            StatusText = p.Total == 0 ? "Checking for new comments…" : $"Scanning {Math.Min(p.Done + 1, p.Total)} of {p.Total} tickets";
        });

        _error = null;
        IsScanning = true;
        StatusText = "Checking for new comments…";
        try
        {
            // Start from what is on disk: the background helper may have scanned last.
            state = await Task.Run(() => store.Load(person.Uid), cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(store, _store) || person.Uid != _person?.Uid) return;
            _state = state;
            RenderItems();
            var scanner = new TicketInboxScanner(service, store, stillCurrent: () => ReferenceEquals(store, _store)
                && string.Equals(account, Tdx?.AuthenticatedUserId, StringComparison.OrdinalIgnoreCase));
            var ran = await scanner.TryRunPassAsync(person, state, progress, () =>
            {
                if (!cts.IsCancellationRequested && ReferenceEquals(state, _state)) RenderItems();
            }, cts.Token);
            _scannedElsewhere = !ran;
            _lastPassUtc = DateTime.UtcNow;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested
            || !string.Equals(account, Tdx?.AuthenticatedUserId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested || !ReferenceEquals(store, _store)) return;
            Log.Warning(ex, "Ticket inbox pass failed");
            _error = ex.Message;
            _lastPassUtc = DateTime.UtcNow;
        }
        finally
        {
            if (ReferenceEquals(_passCts, cts)) IsScanning = false;
        }
        if (state != null && ReferenceEquals(state, _state)) RenderAll();
    }

    // MARK: - Reading what is saved

    private Task? _diskReload;
    private bool _diskReloadAgain;
    private Task? _marksReload;
    private bool _marksReloadAgain;

    /// <summary>Coalesced disk reads never block the UI or replace a running scan's items.</summary>
    private Task ReloadFromDiskAsync()
    {
        if (Services.DemoMode) return Task.CompletedTask;
        if (_pass is { IsCompleted: false }) return ReloadReadMarksAsync();
        _diskReloadAgain = true;
        return _diskReload is { IsCompleted: false } running ? running : _diskReload = ReloadFromDiskLoopAsync();
    }

    private async Task ReloadFromDiskLoopAsync()
    {
        do
        {
            _diskReloadAgain = false;
            if (_person is not { } person || _store is not { } store) return;
            var service = _service;
            try
            {
                var state = await Task.Run(() => store.Load(person.Uid));
                if (!ReferenceEquals(store, _store) || person.Uid != _person?.Uid || service != _service) continue;
                if (_pass is { IsCompleted: false }) ApplyReadMarks(state.ReadMarks);
                else { _state = state; RenderAll(); }
            }
            catch (Exception ex) { Log.Warning(ex, "Ticket Inbox cache could not be reloaded"); }
        } while (_diskReloadAgain);
    }

    private Task ReloadReadMarksAsync()
    {
        _marksReloadAgain = true;
        return _marksReload is { IsCompleted: false } running ? running : _marksReload = ReloadReadMarksLoopAsync();
    }

    private async Task ReloadReadMarksLoopAsync()
    {
        do
        {
            _marksReloadAgain = false;
            if (_person is not { } person || _state == null || _store is not { } store) return;
            var service = _service;
            try
            {
                var marks = await Task.Run(() => store.LoadReadMarks(person.Uid));
                if (ReferenceEquals(store, _store) && person.Uid == _person?.Uid && service == _service) ApplyReadMarks(marks);
            }
            catch (Exception ex) { Log.Warning(ex, "Ticket Inbox read metadata could not be reloaded"); }
        } while (_marksReloadAgain);
    }

    private void ApplyReadMarks(TicketInboxReadMarks marks)
    {
        if (_state is not { } state) return;
        state.ApplyReadMarks(marks);
        RefreshReadRows(state);
    }

    // MARK: - Read state

    /// <summary>Every comment is read.</summary>
    public async Task MarkAllReadAsync()
    {
        if (_state is not { } state || _person is not { } person) return;
        await SaveReadAsync(person, state, state.Items.Select(i => i.FeedId), true);
        if (ReferenceEquals(state, _state)) RenderItems();
    }

    public async Task MarkReadAsync(InboxRowItem row)
    {
        if (_state is not { } state || _person is not { } person) return;
        await SaveReadAsync(person, state, new[] { row.Item.FeedId }, true);
        if (ReferenceEquals(state, _state)) await ReloadReadMarksAsync();
    }

    /// <summary>
    /// A row was opened. With Unread Only its comment stays listed, though opening
    /// the ticket reads it, until the list is filtered again.
    /// </summary>
    public void NoteOpened(InboxRowItem row) => _keepFeedId = row.Item.FeedId;

    /// <summary>Open or close one row's email; only one is open at a time.</summary>
    public void ToggleEmail(InboxRowItem row)
    {
        var open = !row.IsEmailOpen;
        _expandedFeedId = open ? row.Item.FeedId : null;
        foreach (var other in Rows) other.SetEmailOpen(other == row && open);
    }

    public async Task MarkUnreadAsync(InboxRowItem row)
    {
        if (_state is not { } state || _person is not { } person) return;
        await SaveReadAsync(person, state, new[] { row.Item.FeedId }, false);
        if (ReferenceEquals(state, _state)) await ReloadReadMarksAsync();
    }

    /// <summary>
    /// A ticket was shown, by any route: the comments on it up to now are
    /// read, and one that arrives later comes in unread.
    /// </summary>
    public void RecordTicketOpened(int ticketId)
    {
        if (_state is not { } state || _person is not { } person) return;
        var opened = DateTime.UtcNow;
        var ids = state.Items.Where(i => i.TicketId == ticketId).Select(i => i.FeedId).ToArray();
        state.MarkTicketOpened(ticketId, ids, opened);
        RefreshReadRows(state);
        if (Services.DemoMode || _store == null) return;
        _ = SaveChangeAsync(person, state, store => store.RecordTicketOpened(person.Uid, ticketId, ids, opened));
    }

    private Task SaveReadAsync(TicketInboxPerson person, TicketInboxState state, IEnumerable<int> ids, bool read)
    {
        var decisions = ids.ToArray();
        if (Services.DemoMode || _store == null)
        {
            foreach (var id in decisions)
            {
                if (read) state.ReadIds.Add(id); else { state.ReadIds.Remove(id); state.UnreadMarkedAt[id] = DateTime.UtcNow; }
            }
            RefreshReadRows(state);
            return Task.CompletedTask;
        }
        return SaveChangeAsync(person, state, store => store.SetRead(person.Uid, decisions, read));
    }

    /// <summary>Only the requested decisions are changed; the other edition's and the helper's stay intact.</summary>
    private async Task SaveChangeAsync(TicketInboxPerson person, TicketInboxState state, Action<TicketInboxStore> change)
    {
        var store = _store;
        if (store == null) return;
        try
        {
            var previous = _writeTail;
            var write = Task.Run(async () =>
            {
                try { await previous.ConfigureAwait(false); }
                catch { /* A failed decision must not prevent later explicit decisions. */ }
                change(store);
            });
            _writeTail = write;
            await write;
            if (ReferenceEquals(store, _store) && ReferenceEquals(state, _state) && person.Uid == _person?.Uid)
                await ReloadReadMarksAsync();
        }
        catch (Exception ex) { Log.Warning(ex, "Ticket inbox read state could not be saved"); }
    }

    // MARK: - Drawing

    private void RenderAll()
    {
        RenderItems();
        RenderStatus();
    }

    private void RenderStatus()
    {
        if (IsScanning) return;
        StatusText = Tdx == null && !Services.DemoMode
            ? "TeamDynamix is not configured."
            : Services.DemoMode
                ? "Demo data. Nothing is read from TeamDynamix."
                : _person == null
                    ? "Sign in to TeamDynamix to build your inbox. It needs your TeamDynamix person, found from your sign-in email."
                    : _error != null
                        ? $"Last check failed: {_error}"
                        : _scannedElsewhere && _state?.ScannedThrough is { } helperThrough
                            ? $"Kept current by the background helper. Checked {helperThrough.ToLocalTime():MMM d 'at' h:mm tt}."
                            : _state?.ScannedThrough is { } through
                                ? $"Checked {through.ToLocalTime():MMM d 'at' h:mm tt}. Refreshes every 5 minutes."
                                : "Not checked yet.";
    }

    private void RenderItems()
    {
        var state = _state;
        UnreadCount = state?.UnreadCount ?? 0;
        var items = TicketInboxFilter.Visible(state?.Items ?? new List<TicketInboxItem>(), i => state!.IsRead(i), UnreadOnly, _keepFeedId);

        // A refresh that changed nothing keeps the rows, so the scroll position
        // and focus stay where they were.
        if (Rows.Count == items.Count && Rows.Zip(items).All(p => p.First.Matches(p.Second)))
        {
            foreach (var (row, item) in Rows.Zip(items)) row.SetRead(state!.IsRead(item));
        }
        else
        {
            Rows.Clear();
            foreach (var item in items) Rows.Add(new InboxRowItem(item, state!.IsRead(item), item.FeedId == _expandedFeedId));
        }
        if (_published && (state != null || _person == null)) TaskbarBadge.SetUnread(UnreadCount);

        ShowsEmpty = items.Count == 0;
        EmptyText = Tdx == null && !Services.DemoMode
            ? "TeamDynamix is not configured."
            : _person == null
                ? "Sign in to TeamDynamix to see comments that notified you."
                : _error != null
                    ? "The inbox could not be checked. Refresh to try again."
                    : state?.ScannedThrough == null
                        ? "Checking recent comments. Notifications will appear here."
                        : TicketInboxFilter.EmptyText(UnreadOnly);
    }

    private void RefreshReadRows(TicketInboxState state)
    {
        UnreadCount = state.UnreadCount;
        // Unread Only lets a row go the moment it is read.
        if (UnreadOnly) RenderItems();
        else
        {
            foreach (var row in Rows) row.SetRead(state.IsRead(row.Item));
            TaskbarBadge.SetUnread(UnreadCount);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UserPreferences.Changed -= OnPreferencesChanged;
        _passTimer.Stop();
        _reloadTimer.Stop();
        _readDebounce.Stop();
        CancelPass();
        _readWatcher?.Dispose();
        _readWatcher = null;
    }
}

/// <summary>One row of the Inbox list: a comment that notified the person, read or not.</summary>
public sealed partial class InboxRowItem : ObservableObject
{
    public InboxRowItem(TicketInboxItem item, bool isRead, bool isEmailOpen = false)
    {
        Item = item;
        IsRead = isRead;
        IsEmailOpen = isEmailOpen;
    }

    public TicketInboxItem Item { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeadingWeight), nameof(DotOpacity), nameof(SpokenName))]
    public partial bool IsRead { get; private set; }

    public void SetRead(bool read) => IsRead = read;

    /// <summary>The comment's email shows under the row, from its chevron.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmailHtml), nameof(EmailBody), nameof(ChevronAngle), nameof(EmailToggleName), nameof(LoadImagesVisibility))]
    public partial bool IsEmailOpen { get; private set; }

    /// <summary>Remote images were asked for in this email; closing it, or opening another, puts them off again.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmailHtml), nameof(LoadImagesVisibility))]
    public partial bool RemoteImagesLoaded { get; private set; }

    public void SetEmailOpen(bool open)
    {
        IsEmailOpen = open;
        if (!open) RemoteImagesLoaded = false;
    }

    public void LoadRemoteImages() => RemoteImagesLoaded = true;

    /// <summary>The TeamDynamix origin whose images load without asking; null when none is configured.</summary>
    public string? TrustedOrigin => TicketEmailPage.TrustedOrigin(App.Services.Config.Tdx?.GetWebRootUrl());

    /// <summary>The Load Remote Images button: shown only for an open email that has images from other sites.</summary>
    public Visibility LoadImagesVisibility =>
        IsEmailOpen && !RemoteImagesLoaded && TicketEmailPage.HasRemoteImages(Item, TrustedOrigin) ? Visibility.Visible : Visibility.Collapsed;

    public string Author => TicketInboxRowText.Author(Item);
    public string Title => TicketInboxRowText.Title(Item);
    public string Number => TicketInboxRowText.Number(Item);
    public string ShortDate => TicketInboxRowText.ShortDate(Item);
    public string Preview => TicketInboxRowText.OneRun(Item);
    public string SpokenName => TicketInboxRowText.Spoken(Item, IsRead);
    public Visibility PrivateVisibility => Item.IsPrivate ? Visibility.Visible : Visibility.Collapsed;
    public Windows.UI.Text.FontWeight HeadingWeight => IsRead ? FontWeights.Normal : FontWeights.SemiBold;
    public double DotOpacity => IsRead ? 0 : 1;
    public double ChevronAngle => IsEmailOpen ? 90 : 0;
    public string EmailToggleName => IsEmailOpen ? "Hide email" : "Show email";

    /// <summary>The email page, made only while the email is open.</summary>
    public string? EmailHtml => IsEmailOpen ? TicketEmailPage.Build(Item, Item.Created.ToLocalTime().ToString("f"), TrustedOrigin, RemoteImagesLoaded) : null;

    /// <summary>The comment as formatted blocks, for when the email page cannot be drawn.</summary>
    public TdxRichBody? EmailBody => IsEmailOpen ? TicketBodies.Parse(Item.BodyHtml) : null;

    public string PlainBody => Item.Body ?? "";

    /// <summary>The row would draw the same comment, ignoring read state.</summary>
    public bool Matches(TicketInboxItem other) =>
        Item.FeedId == other.FeedId && Item.TicketId == other.TicketId && Item.Created == other.Created
        && Item.TicketTitle == other.TicketTitle && Item.Author == other.Author && Item.Body == other.Body
        && Item.BodyHtml == other.BodyHtml && Item.IsPrivate == other.IsPrivate;
}
