using System.Net;

namespace FleetMate.Core.Models.Tickets;

/// <summary>
/// A ticket being written in the New Ticket dialog: the fields the Mac offers
/// (title, description, classification, type, status, priority, requestor and
/// responsible), the notification choices and the files to attach once the
/// ticket exists. Source, account and group come from the TeamDynamix defaults
/// in settings. Both desktop apps build their request from this, so the rules
/// are written once.
/// </summary>
public sealed class NewTicketDraft
{
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public int? Classification { get; set; } = TdxClassification.ServiceRequest;
    public int? TypeId { get; set; }
    public int? StatusId { get; set; }
    public int? PriorityId { get; set; }
    public TdxPerson? Requestor { get; set; }
    public TdxPerson? Responsible { get; set; }
    public bool NotifyRequestor { get; set; } = true;
    public bool NotifyResponsible { get; set; } = true;

    /// <summary>Full paths of the files picked, in the order they were added.</summary>
    public List<string> Files { get; } = new();

    /// <summary>The responsible is told only when there is one.</summary>
    public bool ShouldNotifyResponsible => NotifyResponsible && Responsible != null;

    /// <summary>A draft for <paramref name="me"/>, who is both requestor and responsible until changed.</summary>
    public static NewTicketDraft For(TdxPerson? me) => new() { Requestor = me, Responsible = me };

    /// <summary>Why the ticket cannot be created yet, or null when it can.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Title)) return "A title is required.";
        if (Requestor?.Uid is not { } uid || uid == Guid.Empty) return "Pick a requestor.";
        return null;
    }

    /// <summary>The TeamDynamix request. Call only when <see cref="Validate"/> is null.</summary>
    public CreateTicketRequest ToRequest()
    {
        var description = DescriptionHtml();
        return new CreateTicketRequest
        {
            Title = Title.Trim(),
            Description = description.Length == 0 ? null : description,
            IsRichHtml = description.Length == 0 ? null : true,
            Classification = Classification,
            TypeId = TypeId ?? 0,
            StatusId = StatusId,
            PriorityId = PriorityId,
            RequestorUid = Requestor?.Uid,
            ResponsibleUid = Responsible?.Uid,
        };
    }

    /// <summary>
    /// The description as the HTML to send: the model's safe HTML when it was
    /// written in the rich editor (a marked draft), otherwise plain text as
    /// paragraphs. Empty when there is nothing to say.
    /// </summary>
    public string DescriptionHtml()
    {
        if (Description.StartsWith(TdxComposerBody.Marker, StringComparison.Ordinal))
            return TdxComposerBody.HtmlFromDraft(Description);
        var text = Description.Trim();
        return text.Length == 0 ? "" : HtmlParagraphs(text);
    }

    /// <summary>Add files not already on the draft; returns how many were added.</summary>
    public int AddFiles(IEnumerable<string> paths)
    {
        var added = 0;
        foreach (var path in paths.Where(p => !string.IsNullOrWhiteSpace(p) && !Files.Contains(p)))
        {
            Files.Add(path);
            added++;
        }
        return added;
    }

    /// <summary>"Name · email", or just the name when there is no email.</summary>
    public static string PersonLabel(TdxPerson? person) =>
        person == null ? "Nobody picked"
        : string.IsNullOrWhiteSpace(person.PrimaryEmail) ? person.DisplayName
        : $"{person.DisplayName} · {person.PrimaryEmail}";

    /// <summary>TDX stores descriptions as HTML; plain newlines collapse without this.</summary>
    public static string HtmlParagraphs(string text) =>
        string.Concat(text.Replace("\r\n", "\n").Split('\n')
            .Select(line => $"<p>{(line.Length == 0 ? "&nbsp;" : WebUtility.HtmlEncode(line))}</p>"));

    /// <summary>What the page says once the ticket exists, naming any file that did not attach.</summary>
    public static string CreatedMessage(int ticketId, IReadOnlyList<string> failedAttachments) =>
        failedAttachments.Count == 0
            ? $"Created #{ticketId}"
            : $"Created #{ticketId}, but these files did not attach: {string.Join(", ", failedAttachments)}";
}

/// <summary>How creating a ticket went: the ticket, or why not, and the files that did not attach.</summary>
public sealed record NewTicketResult(TdxTicket? Ticket, string? Error, IReadOnlyList<string> FailedAttachments)
{
    public bool Succeeded => Ticket != null;
}

/// <summary>
/// Creates the ticket, then attaches the picked files one at a time. The
/// ticket exists whatever happens to the files: a file that cannot be read or
/// is refused is named in <see cref="NewTicketResult.FailedAttachments"/>.
/// </summary>
public static class NewTicketCreator
{
    public const string NotCreated = "TeamDynamix did not create the ticket. See the log for its answer.";

    public static async Task<NewTicketResult> CreateAsync(
        NewTicketDraft draft,
        Func<CreateTicketRequest, bool, bool, Task<TdxTicket?>> create,
        Func<int, string, byte[], Task<bool>> upload,
        Action<string>? progress = null,
        Func<string, Task<byte[]>>? read = null)
    {
        if (draft.Validate() is { } problem) return new(null, problem, Array.Empty<string>());

        progress?.Invoke("Creating…");
        var created = await create(draft.ToRequest(), draft.NotifyRequestor, draft.ShouldNotifyResponsible);
        if (created == null) return new(null, NotCreated, Array.Empty<string>());

        read ??= path => File.ReadAllBytesAsync(path);
        var failed = new List<string>();
        foreach (var file in draft.Files)
        {
            var name = Path.GetFileName(file);
            progress?.Invoke($"Attaching {name}…");
            byte[] bytes;
            try
            {
                bytes = await read(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add(name);
                continue;
            }
            if (!await upload(created.Id, name, bytes)) failed.Add(name);
        }
        return new(created, null, failed);
    }
}
