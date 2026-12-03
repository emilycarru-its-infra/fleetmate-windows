using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using Serilog;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>A file picked for the new ticket.</summary>
public sealed record NewTicketFile(string Path, string Name);

/// <summary>
/// The New Ticket dialog's state: the fields the Mac offers, with the
/// requestor and responsible picked by search, files to attach once the
/// ticket exists, and the notification choices. What a draft needs and how it
/// becomes a request is Core's <see cref="NewTicketDraft"/>; creating it and
/// attaching the files is <see cref="NewTicketCreator"/>. In demo mode nothing
/// is sent.
/// </summary>
public sealed partial class NewTicketViewModel : ObservableObject
{
    private readonly TdxService? _service;
    private readonly ITicketPeopleSource _people;
    private readonly NewTicketDraft _draft;

    /// <param name="service">TeamDynamix, or null in demo mode.</param>
    /// <param name="me">The signed-in person, who is requestor and responsible until changed.</param>
    public NewTicketViewModel(TdxService? service, TdxPerson? me)
    {
        _service = service;
        _people = service != null ? new TdxTicketPeopleSource(service) : DemoTicketPeople.Instance;
        _draft = NewTicketDraft.For(me);
        Classifications = TdxClassification.All.ToList();
        SelectedClassification = TdxClassification.ServiceRequest;
        RequestorLabel = NewTicketDraft.PersonLabel(me);
        ResponsibleLabel = NewTicketDraft.PersonLabel(me);
        Files.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasFiles));
    }

    public IReadOnlyList<KeyValuePair<int, string>> Classifications { get; }

    [ObservableProperty]
    public partial IReadOnlyList<KeyValuePair<int, string>> Types { get; private set; } = Array.Empty<KeyValuePair<int, string>>();

    [ObservableProperty]
    public partial IReadOnlyList<KeyValuePair<int, string>> Statuses { get; private set; } = Array.Empty<KeyValuePair<int, string>>();

    [ObservableProperty]
    public partial IReadOnlyList<KeyValuePair<int, string>> Priorities { get; private set; } = Array.Empty<KeyValuePair<int, string>>();

    [ObservableProperty]
    public partial string Title { get; set; } = "";

    [ObservableProperty]
    public partial string Description { get; set; } = "";

    [ObservableProperty]
    public partial object? SelectedClassification { get; set; }

    [ObservableProperty]
    public partial object? SelectedType { get; set; }

    [ObservableProperty]
    public partial object? SelectedStatus { get; set; }

    [ObservableProperty]
    public partial object? SelectedPriority { get; set; }

    [ObservableProperty]
    public partial string RequestorLabel { get; private set; }

    [ObservableProperty]
    public partial string ResponsibleLabel { get; private set; }

    [ObservableProperty]
    public partial bool NotifyRequestor { get; set; } = true;

    [ObservableProperty]
    public partial bool NotifyResponsible { get; set; } = true;

    /// <summary>Loading the choices, the files going up, or a problem with the draft.</summary>
    [ObservableProperty]
    public partial string StatusText { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    public ObservableCollection<NewTicketFile> Files { get; } = new();

    public bool HasFiles => Files.Count > 0;

    /// <summary>The ticket, once created; null until then.</summary>
    public TdxTicket? Created { get; private set; }

    /// <summary>Files that did not attach; the ticket exists regardless.</summary>
    public IReadOnlyList<string> FailedAttachments { get; private set; } = Array.Empty<string>();

    // MARK: - Choices

    /// <summary>Read TeamDynamix's types, statuses and priorities; demo mode offers fictional ones.</summary>
    public async Task LoadChoicesAsync()
    {
        StatusText = "Loading TeamDynamix choices…";
        try
        {
            var (types, statuses, priorities) = _service is { } service
                ? await ReadAsync(service)
                : (DemoChoices.Types, DemoChoices.Statuses, DemoChoices.Priorities);
            Types = types.OrderBy(t => t.Value).ToList();
            Statuses = statuses.OrderBy(s => s.Value).ToList();
            Priorities = priorities.OrderBy(p => p.Value).ToList();
            if (types.Count == 1) SelectedType = Types[0].Key;
            StatusText = types.Count == 0 ? "TeamDynamix sent no ticket types. Settings' default type is used." : "";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[tickets] Could not read the New Ticket choices");
            StatusText = $"Could not read TeamDynamix's choices: {ex.Message}";
        }

        static async Task<(IReadOnlyDictionary<int, string>, IReadOnlyDictionary<int, string>, IReadOnlyDictionary<int, string>)> ReadAsync(TdxService service)
        {
            var types = service.GetTypesAsync();
            var statuses = service.GetStatusesAsync();
            var priorities = service.GetPrioritiesAsync();
            await Task.WhenAll(types, statuses, priorities);
            return (types.Result, statuses.Result, priorities.Result);
        }
    }

    // MARK: - People

    public async Task<IReadOnlyList<TdxPerson>> SearchPeopleAsync(string query, CancellationToken ct) =>
        TicketPeopleRules.Pickable(await _people.SearchAsync(query.Trim(), 10, ct));

    public void PickRequestor(TdxPerson person)
    {
        _draft.Requestor = person;
        RequestorLabel = NewTicketDraft.PersonLabel(person);
    }

    public void PickResponsible(TdxPerson person)
    {
        _draft.Responsible = person;
        ResponsibleLabel = NewTicketDraft.PersonLabel(person);
    }

    // MARK: - Files

    public void AddFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths.Where(p => !string.IsNullOrWhiteSpace(p) && Files.All(f => f.Path != p)))
            Files.Add(new NewTicketFile(path, System.IO.Path.GetFileName(path)));
    }

    public void RemoveFile(NewTicketFile file) => Files.Remove(file);

    // MARK: - Create

    /// <summary>
    /// Create the ticket and attach the files. False, after saying why in
    /// <see cref="StatusText"/>, when nothing was created; the dialog stays open.
    /// </summary>
    public async Task<bool> CreateAsync()
    {
        _draft.Title = Title;
        _draft.Description = Description;
        _draft.Classification = SelectedClassification as int?;
        _draft.TypeId = SelectedType as int?;
        _draft.StatusId = SelectedStatus as int?;
        _draft.PriorityId = SelectedPriority as int?;
        _draft.NotifyRequestor = NotifyRequestor;
        _draft.NotifyResponsible = NotifyResponsible;
        _draft.Files.Clear();
        _draft.Files.AddRange(Files.Select(f => f.Path));

        if (_service is not { } service)
        {
            StatusText = "Demo data can't be changed.";
            return false;
        }
        if (_draft.Validate() is { } problem)
        {
            StatusText = problem;
            return false;
        }

        IsBusy = true;
        try
        {
            var result = await NewTicketCreator.CreateAsync(_draft, service.CreateTicketAsync, service.UploadAttachmentAsync,
                message => StatusText = message);
            if (result.Ticket is not { } ticket)
            {
                StatusText = result.Error ?? NewTicketCreator.NotCreated;
                return false;
            }
            Created = ticket;
            FailedAttachments = result.FailedAttachments;
            StatusText = "";
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }
}

/// <summary>Fictional choices for the New Ticket dialog in demo mode.</summary>
internal static class DemoChoices
{
    public static IReadOnlyDictionary<int, string> Types { get; } = new Dictionary<int, string>
    {
        [1] = "Access", [2] = "Account", [3] = "Classroom", [4] = "Hardware", [5] = "Network", [6] = "Software",
    };

    public static IReadOnlyDictionary<int, string> Statuses { get; } = new Dictionary<int, string>
    {
        [1] = "New", [2] = "In Process", [3] = "Awaiting Input", [4] = "On Hold",
    };

    public static IReadOnlyDictionary<int, string> Priorities { get; } = new Dictionary<int, string>
    {
        [1] = "Low", [2] = "Medium", [3] = "High", [4] = "Emergency",
    };
}
