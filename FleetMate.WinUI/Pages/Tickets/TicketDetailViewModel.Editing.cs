using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using Serilog;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// Editing the open ticket, as on the Mac: field picks are held for Save
/// and Discard, assignment is held with them, and the description, parent
/// and comments are sent on their own. The rules are Core's
/// <see cref="TicketPendingEdits"/>, <see cref="TicketEditor"/> and
/// <see cref="TicketNotifyRecipients"/>; nothing is sent in demo mode.
/// </summary>
public sealed partial class TicketDetailViewModel
{
    private TicketReader? _reader;
    private TdxService? _service;
    private Func<TdxPerson?> _me = () => null;
    private TicketPendingEdits? _edits;
    private Task<Choices>? _choices;
    private int? _shownTicketId;
    private readonly Dictionary<int, TicketCommentDraft> _drafts = new();
    private readonly Dictionary<int, string> _replyDrafts = new();
    private readonly TicketFeedPending _pending = new();
    private UnsentDraftStore? _draftStore;
    private string? _draftStoreKey;
    private CancellationTokenSource? _draftSave;

    /// <summary>The service edits go to, and the signed-in person; null in demo mode, where nothing is sent.</summary>
    public void Attach(TdxService? service, Func<TdxPerson?> me, ITicketPeopleSource? demoPeople = null)
    {
        _service = service;
        _me = me;
        People.Attach(service != null ? new TdxTicketPeopleSource(service) : demoPeople, canEdit: service != null);
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanEditDescription));
    }

    /// <summary>The pane can send changes: a service is there and not in demo mode.</summary>
    public bool CanEdit => _service != null;

    /// <summary>An edit landed; the page puts the ticket in the cache and redraws the list.</summary>
    public event Action<TdxTicket>? Edited;

    /// <summary>Something to tell the person: what was saved, or why it was not.</summary>
    public event Action<string, bool>? Reported;

    private void Report(string message, bool error = false) => Reported?.Invoke(message, error);

    // MARK: - Switching tickets

    /// <summary>
    /// Another ticket takes the pane: its unsent comment is stashed and comes
    /// back with it, and unsaved picks belong to their ticket and are dropped,
    /// as on the Mac. The same ticket again keeps both.
    /// </summary>
    private void SwitchTo(TdxTicket? ticket)
    {
        if (ticket?.Id == _shownTicketId) return;
        StashDraft();
        _edits = ticket == null ? null : new TicketPendingEdits(ticket);
        _shownTicketId = ticket?.Id;
        IsEditingDescription = false;
        var draft = ticket != null ? _drafts.GetValueOrDefault(ticket.Id) ?? SavedDraft(ticket.Id) : TicketCommentDraft.Empty;
        _restoringDraft = true;
        CommentText = draft.Text;
        IsPrivate = draft.IsPrivate;
        _pendingNotifyIds = draft.NotifyIds.ToHashSet();
        IsComposeOpen = false;
        ReplyingTo = null;
        _restoringDraft = false;
        Recipients.Clear();
        People.Reset(ticket?.Id);
        RestoreCommentFiles(ticket?.Id);
        RaiseEdits();
    }

    /// <summary>A newer copy of the open ticket arrived: the held picks follow it, the pickers and recipients redraw.</summary>
    private void Followed(TdxTicket ticket)
    {
        if (_edits?.TicketId == ticket.Id) _edits.Rebase(ticket); else _edits = new TicketPendingEdits(ticket);
        BuildRecipients(ticket);
        RaiseEdits();
        _ = FillPickersAsync(ticket);
    }

    private void StashDraft()
    {
        if (_shownTicketId is not { } previous) return;
        var draft = CurrentDraft();
        if (draft.IsEmpty) _drafts.Remove(previous); else _drafts[previous] = draft;
        StashCommentFiles(previous);
        SaveDraftsNow(previous);
    }

    // MARK: - Unsent text on disk

    /// <summary>
    /// The store for this edition, the signed-in account and the service; null
    /// in demo mode and before the person is known, where nothing is kept.
    /// </summary>
    private UnsentDraftStore? DraftStore()
    {
        if (_service is not { } service || _me()?.Uid is not { } uid || uid == Guid.Empty) return null;
        var key = $"{service.InboxServiceUrl}|{uid}";
        if (_draftStore != null && _draftStoreKey == key) return _draftStore;
        try
        {
            _draftStore = UnsentDraftStore.ForScope(service.InboxServiceUrl, uid);
            _draftStoreKey = key;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[tickets] Unsent drafts are not kept for this service");
            _draftStore = null;
        }
        return _draftStore;
    }

    /// <summary>A comment brought back from disk starts Private: its setting was not saved, and showing a requestor a staff note is worse than the reverse.</summary>
    private TicketCommentDraft SavedDraft(int ticketId) =>
        DraftStore()?.Comment(ticketId) is { Length: > 0 } text ? new TicketCommentDraft(text, true, Array.Empty<string>()) : TicketCommentDraft.Empty;

    private Dictionary<int, string> ReplyTexts()
    {
        var ids = _feed.Select(e => e.Id).ToHashSet();
        var texts = _replyDrafts.Where(p => ids.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
        if (ReplyingTo is { } open)
        {
            if (TdxComposerBody.IsBlank(ReplyText)) texts.Remove(open.Entry.Id); else texts[open.Entry.Id] = ReplyText;
        }
        return texts;
    }

    /// <summary>Write the open ticket's unsent comment and replies now, and drop a save still waiting.</summary>
    private void SaveDraftsNow(int ticketId)
    {
        _draftSave?.Cancel();
        _draftSave = null;
        if (DraftStore() is not { } store) return;
        store.SetComment(ticketId, CommentText);
        store.SetReplies(ticketId, ReplyTexts(), _feed.Select(e => e.Id).ToArray());
    }

    /// <summary>Save once typing pauses, so a keystroke is not a disk write.</summary>
    private void SaveDraftsSoon()
    {
        if (_restoringDraft || _shownTicketId is not { } ticketId || DraftStore() is not { } store) return;
        var comment = CommentText;
        var replies = ReplyTexts();
        var entries = _feed.Select(e => e.Id).ToArray();
        _draftSave?.Cancel();
        var cts = _draftSave = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(500, cts.Token); }
            catch (OperationCanceledException) { return; }
            store.SetComment(ticketId, comment);
            store.SetReplies(ticketId, replies, entries);
        });
    }

    /// <summary>The comment is posted or cleared: its saved text goes with it.</summary>
    private void ForgetSavedComment(int ticketId)
    {
        _draftSave?.Cancel();
        _draftSave = null;
        DraftStore()?.SetComment(ticketId, null);
    }

    /// <summary>Bring back replies left unsent by a restart, and reopen the composer under the first one.</summary>
    private void RestoreSavedReplies()
    {
        if (_shownTicketId is not { } ticketId || DraftStore() is not { } store) return;
        var saved = store.Replies(ticketId);
        if (saved.Count == 0) return;
        foreach (var entry in Feed)
        {
            if (_replyDrafts.ContainsKey(entry.Entry.Id) || !saved.TryGetValue(entry.Entry.Id, out var text)) continue;
            _replyDrafts[entry.Entry.Id] = text;
            if (ReplyingTo == null) ReplyingTo = entry;
        }
    }

    private TicketCommentDraft CurrentDraft() =>
        new(CommentText, IsPrivate, Recipients.Where(r => r.IsChecked).Select(r => r.Recipient.Id).ToArray());

    // MARK: - Field pickers

    public FieldPicker StatusPicker { get; } = new(TicketDetailFields.Status);
    public FieldPicker PriorityPicker { get; } = new(TicketDetailFields.Priority);
    public FieldPicker ClassificationPicker { get; } = new(TicketDetailFields.Classification);
    public FieldPicker FormPicker { get; } = new(TicketDetailFields.Form);
    public FieldPicker ServicePicker { get; } = new(TicketDetailFields.Service);
    public FieldPicker TypePicker { get; } = new(TicketDetailFields.Type);
    public FieldPicker GroupPicker { get; } = new(TicketDetailFields.Group);

    private IEnumerable<FieldPicker> Pickers =>
        [StatusPicker, PriorityPicker, ClassificationPicker, FormPicker, ServicePicker, TypePicker, GroupPicker];

    private sealed record Choices(
        IReadOnlyDictionary<int, string> Statuses, IReadOnlyDictionary<int, string> Priorities,
        IReadOnlyDictionary<int, string> Types, IReadOnlyDictionary<int, string> Forms,
        IReadOnlyDictionary<int, string> Services, IReadOnlyDictionary<int, string> Groups);

    private static readonly Choices None = new(
        new Dictionary<int, string>(), new Dictionary<int, string>(), new Dictionary<int, string>(),
        new Dictionary<int, string>(), new Dictionary<int, string>(), new Dictionary<int, string>());

    /// <summary>TeamDynamix's choices, read once. A list that cannot be read leaves the ticket's own value as the only choice.</summary>
    private Task<Choices> LoadChoicesAsync()
    {
        if (_service is not { } service) return Task.FromResult(None);
        return _choices ??= Load();

        async Task<Choices> Load()
        {
            try
            {
                var statuses = service.GetStatusesAsync();
                var priorities = service.GetPrioritiesAsync();
                var types = service.GetTypesAsync();
                var forms = service.GetFormsAsync();
                var services = service.GetServicesAsync();
                var groups = service.GetGroupsAsync();
                await Task.WhenAll(statuses, priorities, types, forms, services, groups);
                return new(statuses.Result, priorities.Result, types.Result, forms.Result, services.Result, groups.Result);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[tickets] Could not read the ticket field choices");
                _choices = null;
                return None;
            }
        }
    }

    /// <summary>
    /// Fill each picker with TeamDynamix's choices and select the ticket's
    /// value, or the held pick. The ticket's own value is always a choice, so
    /// a picker never reads blank.
    /// </summary>
    private async Task FillPickersAsync(TdxTicket ticket)
    {
        var choices = await LoadChoicesAsync();
        if (Ticket?.Id != ticket.Id) return;
        var classes = TdxClassification.All.ToDictionary(c => c.Key, c => c.Value);
        StatusPicker.Fill(choices.Statuses, ticket.StatusId, ticket.StatusName);
        PriorityPicker.Fill(choices.Priorities, ticket.PriorityId, ticket.PriorityName);
        ClassificationPicker.Fill(classes, ticket.Classification, ticket.ClassificationName ?? TdxClassification.Name(ticket.Classification));
        FormPicker.Fill(choices.Forms, ticket.FormId, ticket.FormName);
        ServicePicker.Fill(choices.Services, ticket.ServiceId, ticket.ServiceName);
        TypePicker.Fill(choices.Types, ticket.TypeId, ticket.TypeName);
        GroupPicker.Fill(choices.Groups, ticket.ResponsibleGroupId, ticket.ResponsibleGroupName);
        foreach (var picker in Pickers)
        {
            picker.CanPick = CanEdit;
            picker.Picked = OnPicked;
            if (_edits is { } edits && edits.TicketId == ticket.Id && edits.IsEdited(picker.Field))
                picker.Show(edits.Value(picker.Field) as int?, picker.Field == TicketDetailFields.Group ? edits.GroupName : null);
            picker.IsEdited = _edits?.IsEdited(picker.Field) == true;
        }
    }

    private void OnPicked(FieldPicker picker, int value)
    {
        if (Ticket is not { } ticket) return;
        if (_edits?.TicketId != ticket.Id) _edits = new TicketPendingEdits(ticket);
        _edits.Set(picker.Field, value);
        picker.IsEdited = _edits.IsEdited(picker.Field);
        RaiseEdits();
    }

    // MARK: - Save and Discard

    public bool HasEdits => _edits is { HasEdits: true } edits && edits.TicketId == Ticket?.Id;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    public partial bool IsSaving { get; private set; }

    public bool CanSave => HasEdits && !IsSaving;

    private void RaiseEdits()
    {
        OnPropertyChanged(nameof(HasEdits));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(ShownResponsible));
        OnPropertyChanged(nameof(ResponsibleIsPending));
        OnPropertyChanged(nameof(CanAssignToMe));
        OnPropertyChanged(nameof(CanUnassign));
        OnPropertyChanged(nameof(Requestor));
        OnPropertyChanged(nameof(RequestorEmail));
        OnPropertyChanged(nameof(RequestorIsPending));
        OnPropertyChanged(nameof(RequestorToolTip));
    }

    /// <summary>Save the held picks in one update; Ctrl+Enter does the same.</summary>
    [RelayCommand]
    public async Task SaveAsync()
    {
        if (IsSaving || Ticket is not { } ticket || _edits is not { HasEdits: true } edits || edits.TicketId != ticket.Id) return;
        if (_service is not { } service)
        {
            Report("Demo data can't be changed.");
            return;
        }
        IsSaving = true;
        try
        {
            Report($"Saving #{ticket.Id}…");
            var outcome = await TicketEditor.SaveAsync(service, ticket, edits);
            if (outcome.Updated is not { } updated)
            {
                Report(outcome.Message, error: true);
                return;
            }
            Apply(updated);
            Report(outcome.Message);
        }
        finally
        {
            IsSaving = false;
            RaiseEdits();
        }
    }

    /// <summary>Drop the held picks and show the ticket as TeamDynamix holds it.</summary>
    [RelayCommand]
    public void Discard()
    {
        _edits?.Clear();
        if (Ticket is { } ticket) _ = FillPickersAsync(ticket);
        RaiseEdits();
    }

    private void Apply(TdxTicket updated)
    {
        if (Ticket?.Id != updated.Id) return;
        Ticket = updated;
        Followed(updated);
        Edited?.Invoke(updated);
    }

    // MARK: - Responsible

    /// <summary>The responsible as Save will leave it.</summary>
    public string ShownResponsible
    {
        get
        {
            if (Ticket is not { } ticket) return "-";
            var edits = _edits?.TicketId == ticket.Id ? _edits : null;
            var uid = edits != null ? edits.ResponsibleUid : ticket.ResponsibleUid is { } u && u != Guid.Empty ? u : null;
            var name = edits != null ? edits.ResponsibleName : ticket.ResponsibleFullName;
            return uid == null ? TicketBoardLayout.Unassigned : name ?? "-";
        }
    }

    public bool ResponsibleIsPending => _edits?.TicketId == Ticket?.Id && _edits?.IsResponsibleEdited == true;

    public string ResponsibleToolTip => ResponsibleIsPending ? "Not saved yet. Save sends it with the other changes." : "";

    private Guid? HeldResponsibleUid => Ticket is not { } ticket ? null
        : _edits?.TicketId == ticket.Id ? _edits.ResponsibleUid
        : ticket.ResponsibleUid is { } u && u != Guid.Empty ? u : null;

    public bool CanAssignToMe => CanEdit && Ticket != null && (_me()?.Uid is not { } me || me != HeldResponsibleUid);

    public bool CanUnassign => CanEdit && HeldResponsibleUid != null;

    [RelayCommand]
    private async Task AssignToMeAsync()
    {
        if (_service is not { } service || Ticket is null) return;
        var me = _me() ?? await service.GetMeAsync();
        if (me?.Uid is not { } uid || uid == Guid.Empty)
        {
            Report("Could not resolve your TeamDynamix person. Sign in to TeamDynamix first.", error: true);
            return;
        }
        HoldResponsible(uid, me.FullName ?? me.DisplayName);
    }

    [RelayCommand]
    private void Unassign() => HoldResponsible(null, null);

    private void HoldResponsible(Guid? uid, string? name)
    {
        if (Ticket is not { } ticket) return;
        if (_edits?.TicketId != ticket.Id) _edits = new TicketPendingEdits(ticket);
        _edits.SetResponsible(uid, name);
        RaiseEdits();
        OnPropertyChanged(nameof(ResponsibleToolTip));
    }

    /// <summary>The Reassign search's notify choice, kept with this ticket's held edits.</summary>
    public bool NotifyNewResponsible
    {
        get => _edits?.NotifyNewResponsible ?? true;
        set
        {
            if (Ticket is not { } ticket) return;
            if (_edits?.TicketId != ticket.Id) _edits = new TicketPendingEdits(ticket);
            _edits.NotifyNewResponsible = value;
            OnPropertyChanged();
        }
    }

    public const int MinimumSearch = 2;

    /// <summary>People and groups who can own tickets, current responsible first marked.</summary>
    public async Task<IReadOnlyList<ReassignCandidate>> SearchResponsiblesAsync(string query, CancellationToken ct)
    {
        if (_service is not { } service || query.Trim().Length < MinimumSearch) return Array.Empty<ReassignCandidate>();
        var found = await service.SearchEligibleResponsiblesAsync(query.Trim(), ct);
        var ticket = Ticket;
        var currentGroup = _edits?.TicketId == ticket?.Id ? _edits?.Value(TicketDetailFields.Group) as int? ?? ticket?.ResponsibleGroupId : ticket?.ResponsibleGroupId;
        return TdxEligibleAssignment.Ordered(found)
            .Where(a => a.ResponsibleUpdates() != null)
            .Select(a => new ReassignCandidate(a, a.IsCurrent(HeldResponsibleUid, currentGroup)))
            .ToList();
    }

    /// <summary>A person picked in Reassign becomes responsible; a group takes the ticket on its own, as TeamDynamix's picker does.</summary>
    public void PickResponsible(ReassignCandidate candidate)
    {
        if (Ticket is not { } ticket) return;
        if (_edits?.TicketId != ticket.Id) _edits = new TicketPendingEdits(ticket);
        if (candidate.Assignment.Uid is { } uid) HoldResponsible(uid, candidate.Assignment.DisplayName);
        else if (candidate.Assignment.GroupId is { } groupId)
        {
            _edits.AssignToGroup(groupId, candidate.Assignment.DisplayName);
            GroupPicker.Show(groupId, candidate.Assignment.DisplayName);
            GroupPicker.IsEdited = true;
            RaiseEdits();
        }
    }

    // MARK: - Description

    [ObservableProperty]
    public partial bool IsEditingDescription { get; set; }

    /// <summary>The description's HTML the editor starts from.</summary>
    [ObservableProperty]
    public partial string DescriptionOriginalHtml { get; set; } = "";

    /// <summary>The description as the body model writes it, or null while nothing has changed.</summary>
    [ObservableProperty]
    public partial string? DescriptionEditedHtml { get; set; }

    /// <summary>Counts each edit started, so the editor loads afresh even for the same text.</summary>
    [ObservableProperty]
    public partial int DescriptionEditToken { get; set; }

    private TdxTicket? _blockedFor;
    private string? _blocked;

    /// <summary>Why the description cannot be edited without losing formatting, or null when it can.</summary>
    private string? DescriptionBlockedNotice
    {
        get
        {
            if (Ticket is not { } ticket) return null;
            if (!ReferenceEquals(_blockedFor, ticket))
            {
                _blockedFor = ticket;
                _blocked = TdxBodyEditorState.UnavailableNotice(TdxRichBody.HtmlForDescription(ticket.Description), TicketBodies.WebRoot);
            }
            return _blocked;
        }
    }

    public bool CanEditDescription => CanEdit && DescriptionBlockedNotice is null;

    public string EditDescriptionTip => DescriptionBlockedNotice ?? "Edit the description";

    [RelayCommand]
    private void EditDescription()
    {
        if (DescriptionBlockedNotice is { } notice)
        {
            Report(notice, error: true);
            return;
        }
        DescriptionOriginalHtml = TdxRichBody.HtmlForDescription(Ticket?.Description);
        DescriptionEditedHtml = null;
        DescriptionEditToken++;
        IsEditingDescription = true;
    }

    [RelayCommand]
    private void CancelDescription() => IsEditingDescription = false;

    [RelayCommand]
    private async Task SaveDescriptionAsync()
    {
        if (Ticket is not { } ticket) return;
        if (_service is not { } service)
        {
            Report("Demo data can't be changed.");
            return;
        }
        var outcome = await TicketEditor.SaveDescriptionHtmlAsync(service, ticket, DescriptionEditedHtml);
        if (outcome == null)
        {
            IsEditingDescription = false;
            return;
        }
        if (outcome.Updated is not { } updated)
        {
            Report(outcome.Message, error: true);
            return;
        }
        IsEditingDescription = false;
        Apply(updated);
        Report(outcome.Message);
    }

    // MARK: - Parent

    /// <summary>Set the parent from "#123", or clear it when empty; the result is the hint to show, or null when done.</summary>
    public async Task<string?> SetParentAsync(string text)
    {
        if (Ticket is not { } ticket) return null;
        var (parentId, error) = TicketEditor.ParseParent(text, ticket.Id);
        if (error != null) return error;
        if (_service is not { } service) return "Demo data can't be changed.";
        Report(parentId == null ? "Clearing the parent…" : $"Setting parent to #{parentId}…");
        var outcome = await TicketEditor.SetParentAsync(service, ticket.Id, parentId);
        if (outcome.Updated is { } updated) Apply(updated);
        Report(outcome.Message, !outcome.Succeeded);
        return null;
    }

    /// <summary>Create a parent with this ticket's queue fields; the result is the hint, or null when done.</summary>
    public async Task<string?> CreateParentAsync(string title, Action<TdxTicket> created)
    {
        if (Ticket is not { } child) return null;
        if (string.IsNullOrWhiteSpace(title)) return "Enter a title.";
        if (_service is not { } service) return "Demo data can't be changed.";
        Report("Creating the parent ticket…");
        var (parent, outcome) = await TicketEditor.CreateParentAsync(service, child, title);
        if (parent != null) created(parent);
        if (outcome.Updated is { } updated) Apply(updated);
        Report(outcome.Message, !outcome.Succeeded);
        return null;
    }

    // MARK: - Compose

    private bool _restoringDraft;
    private HashSet<string> _pendingNotifyIds = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPost), nameof(AddCommentLabel))]
    public partial string CommentText { get; set; } = "";

    [ObservableProperty]
    public partial bool IsPrivate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddCommentLabel))]
    public partial bool IsComposeOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPost))]
    public partial bool IsPosting { get; private set; }

    partial void OnCommentTextChanged(string value) => SaveDraftsSoon();

    public bool CanPost => !IsPosting && (!TdxComposerBody.IsBlank(CommentText) || HasCommentFiles);

    /// <summary>"Add Comment (Draft)" while closed over unsent text or files, as on the Mac.</summary>
    public string AddCommentLabel => TicketsPageSync.AddCommentLabel(IsComposeOpen, CommentText, HasCommentFiles);

    /// <summary>Everyone the comment can notify: the group, requestor, responsible, contacts and people in attributes.</summary>
    public ObservableCollection<NotifyChoice> Recipients { get; } = new();

    private void BuildRecipients(TdxTicket ticket)
    {
        var ticked = Recipients.Count > 0
            ? Recipients.Where(r => r.IsChecked).Select(r => r.Recipient.Id).ToHashSet()
            : _pendingNotifyIds;
        Recipients.Clear();
        var peopleKnown = People.LoadedTicketId == ticket.Id;
        foreach (var recipient in TicketNotifyRecipients.Build(
            ticket,
            peopleKnown ? People.GroupMembers : null,
            peopleKnown ? People.Contacts : null,
            peopleKnown ? People.AttributePeople : null))
            Recipients.Add(new NotifyChoice(recipient, ticked.Contains(recipient.Id)));
        OnPropertyChanged(nameof(HasRecipients));
    }

    public bool HasRecipients => Recipients.Count > 0;

    [RelayCommand]
    private void ToggleCompose() => IsComposeOpen = !IsComposeOpen;

    /// <summary>
    /// Quote in New Comment: the entry quoted ahead of any text already there,
    /// as a block quote that opens with who wrote it, then a paragraph to type
    /// in. A private entry keeps the reply private.
    /// </summary>
    public void Quote(TicketFeedItem entry)
    {
        CommentText = TdxComposerBody.DraftQuoting(entry.Entry.Body, entry.Author, CommentText, TicketBodies.WebRoot);
        if (entry.Entry.IsPrivate) IsPrivate = true;
        IsComposeOpen = true;
    }

    /// <summary>
    /// Post the comment. Files go to the ticket first and the text is posted
    /// only when they all landed (<see cref="CommentPostFlow"/>). Only a
    /// success clears the box: the comment is the person's work, and losing it
    /// to a refused post is worse than the failure.
    /// </summary>
    [RelayCommand]
    public async Task PostCommentAsync()
    {
        if (!CanPost || Ticket is not { } ticket) return;
        if (_service is not { } service)
        {
            Report("Demo data can't be changed.");
            return;
        }
        var submitted = CurrentDraft();
        var html = TdxComposerBody.HtmlFromDraft(submitted.Text);
        var notify = TicketNotifyRecipients.SelectedEmails(Recipients.Select(r => r.Recipient), submitted.NotifyIds.ToHashSet());
        IsPosting = true;
        try
        {
            var outcome = await CommentPostFlow.RunAsync(
                CommentFiles.ToList(), html.Length > 0,
                async file =>
                {
                    var bytes = await File.ReadAllBytesAsync(file.Path);
                    await service.UploadAttachmentOrThrowAsync(ticket.Id, file.Name, bytes, isPrivate: submitted.IsPrivate);
                },
                count => TicketEditor.PostCommentAsync(service, ticket.Id, html, submitted.IsPrivate, notify, count, isRichHtml: true,
                    posted: entry => _pending.AddComment(entry, ticket.Id)),
                message => Report(message),
                landed => RemoveCommentFiles(landed));
            if (!outcome.Attempted) return;
            if (outcome.Landed.Count > 0) await RefreshAttachmentsAsync(ticket.Id);
            Report(outcome.Message ?? "", outcome.IsError);
            if (outcome.IsError) return;

            if (!outcome.CommentPosted)
            {
                if (Ticket?.Id == ticket.Id) IsComposeOpen = false;
                return;
            }
            ShowPending(ticket.Id);
            if (Ticket?.Id != ticket.Id)
            {
                if (_drafts.GetValueOrDefault(ticket.Id) is { } saved && saved.Matches(submitted))
                {
                    _drafts.Remove(ticket.Id);
                    ForgetSavedComment(ticket.Id);
                }
                return;
            }
            if (CurrentDraft().Matches(submitted))
            {
                _drafts.Remove(ticket.Id);
                CommentText = "";
                ForgetSavedComment(ticket.Id);
                IsPrivate = false;
                foreach (var r in Recipients) r.IsChecked = false;
                IsComposeOpen = false;
            }
            await RefreshFeedAsync(ticket.Id);
        }
        catch (Exception ex)
        {
            Report(ex is TdxCommentException ? ex.Message : $"Error: {ex.Message}", error: true);
        }
        finally
        {
            IsPosting = false;
        }
    }

    // MARK: - Replies

    /// <summary>The thread whose reply composer is open; TeamDynamix threads are one level deep.</summary>
    [ObservableProperty]
    public partial TicketFeedItem? ReplyingTo { get; set; }

    [ObservableProperty]
    public partial string ReplyText { get; set; } = "";

    partial void OnReplyingToChanged(TicketFeedItem? oldValue, TicketFeedItem? newValue)
    {
        if (oldValue != null) FeedReplyDrafts.Keep(_replyDrafts, oldValue.Entry.Id, ReplyText);
        ReplyText = newValue != null ? _replyDrafts.GetValueOrDefault(newValue.Entry.Id) ?? "" : "";
    }

    partial void OnReplyTextChanged(string value) => SaveDraftsSoon();

    public void OpenReply(TicketFeedItem thread) => ReplyingTo = thread;

    public void CancelReply() => ReplyingTo = null;

    public async Task PostReplyAsync()
    {
        if (ReplyingTo is not { } thread || TdxComposerBody.IsBlank(ReplyText) || Ticket is not { } ticket) return;
        if (_service is not { } service)
        {
            Report("Demo data can't be changed.");
            return;
        }
        var text = ReplyText;
        try
        {
            var posted = await service.ReplyToFeedEntryAsync(thread.Entry.Id, TdxComposerBody.HtmlFromDraft(text), isHtml: true);
            if (posted != null) _pending.AddReply(posted, thread.Entry.Id, ticket.Id);
            FeedReplyDrafts.Posted(_replyDrafts, thread.Entry.Id, text);
            if (ReferenceEquals(ReplyingTo, thread) && ReplyText == text)
            {
                _replyDrafts.Remove(thread.Entry.Id);
                ReplyText = "";
                ReplyingTo = null;
                SaveDraftsNow(ticket.Id);
            }
            Report("Reply added");
            ShowPending(ticket.Id);
            await RefreshFeedAsync(ticket.Id);
        }
        catch (Exception ex)
        {
            Report(ex is TdxFeedReplyException ? ex.Message : $"Couldn't reply: {ex.Message}", error: true);
        }
    }

    /// <summary>Only the signed-in person's own replies can be deleted, as on the Mac.</summary>
    public bool CanDelete(TicketFeedItem reply) =>
        CanEdit && reply.IsReply && TdxFeedReplyRequest.CanDelete(reply.Entry.CreatedUid, _me()?.Uid);

    public async Task DeleteReplyAsync(TicketFeedItem thread, TicketFeedItem reply)
    {
        if (_service is not { } service || Ticket is not { } ticket) return;
        try
        {
            await service.DeleteFeedReplyAsync(thread.Entry.Id, reply.Entry.Id);
            _pending.RemoveReply(reply.Entry.Id);
            Report("Reply deleted");
            await RefreshFeedAsync(ticket.Id);
        }
        catch (Exception ex)
        {
            Report(ex is TdxFeedReplyException ? ex.Message : $"Couldn't delete the reply: {ex.Message}", error: true);
        }
    }

    /// <summary>Read the open ticket's activity again; it paints only if no other open started meanwhile.</summary>
    private async Task RefreshFeedAsync(int ticketId)
    {
        if (_reader is not { } reader || _loads.Current is not { } load || load.TicketId != ticketId) return;
        var feed = await reader.Feed(ticketId);
        if (!_loads.IsCurrent(load)) return;
        _feed = _pending.Merge(feed, ticketId);
        ShowFeed();
    }

    /// <summary>Put what was just posted on screen now, ahead of TeamDynamix listing it.</summary>
    private void ShowPending(int ticketId)
    {
        if (Ticket?.Id != ticketId) return;
        _feed = _pending.Apply(_feed, ticketId);
        ShowFeed();
    }
}

/// <summary>One detail field picker: TeamDynamix's choices, the ticket's value, and whether a pick is held.</summary>
public sealed partial class FieldPicker : ObservableObject
{
    private bool _filling;

    public FieldPicker(string field) => Field = field;

    public string Field { get; }
    public string Label => TicketDetailFields.Label(Field);

    /// <summary>Called with a pick the person made, not one shown from the ticket.</summary>
    public Action<FieldPicker, int>? Picked { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEnabled))]
    public partial IReadOnlyList<KeyValuePair<int, string>> Choices { get; private set; } = Array.Empty<KeyValuePair<int, string>>();

    [ObservableProperty]
    public partial object? SelectedValue { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEnabled))]
    public partial bool CanPick { get; set; }

    /// <summary>A pick is held for Save; the picker says "not saved yet".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PendingText))]
    public partial bool IsEdited { get; set; }

    public string PendingText => IsEdited ? "Not saved yet" : "";

    public bool IsEnabled => CanPick && Choices.Count > 0;

    partial void OnSelectedValueChanged(object? value)
    {
        if (!_filling && value is int picked) Picked?.Invoke(this, picked);
    }

    public void Fill(IReadOnlyDictionary<int, string> options, int? current, string? currentName)
    {
        _filling = true;
        Choices = TicketDetailFields.Choices(options, current, currentName, Label);
        SelectedValue = current is int id && id > 0 ? id : null;
        _filling = false;
    }

    /// <summary>Show a held value, adding it as a choice when the list does not offer it.</summary>
    public void Show(int? value, string? name)
    {
        _filling = true;
        if (value is int id && Choices.All(c => c.Key != id))
            Choices = TicketDetailFields.Choices(Choices.ToDictionary(c => c.Key, c => c.Value), id, name, Label);
        SelectedValue = value;
        _filling = false;
    }
}

/// <summary>One person a comment can notify, with its box.</summary>
public sealed partial class NotifyChoice : ObservableObject
{
    public NotifyChoice(NotifyRecipient recipient, bool isChecked)
    {
        Recipient = recipient;
        _isChecked = isChecked;
    }

    public NotifyRecipient Recipient { get; }
    public string Label => Recipient.Label;
    public string Emails => string.Join(", ", Recipient.Emails);

    private bool _isChecked;

    public bool IsChecked
    {
        get => _isChecked;
        set => SetProperty(ref _isChecked, value);
    }
}

/// <summary>One person or group in the Reassign search.</summary>
public sealed class ReassignCandidate
{
    public ReassignCandidate(TdxEligibleAssignment assignment, bool isCurrent)
    {
        Assignment = assignment;
        IsCurrent = isCurrent;
    }

    public TdxEligibleAssignment Assignment { get; }
    public bool IsCurrent { get; }
    public string DisplayName => Assignment.DisplayName;
    public string Subtitle => Assignment.Subtitle;
    public string Glyph => Assignment.IsUser ? "" : "";
    public Microsoft.UI.Xaml.Visibility CurrentVisibility => IsCurrent ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public string SpokenName => (Assignment.IsUser ? DisplayName : $"{DisplayName}, group") + (IsCurrent ? ", current responsible" : "");
}
