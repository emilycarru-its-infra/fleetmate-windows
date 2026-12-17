using System.Text.Json;
using FleetMate.Core.Config;
using FleetMate.Core.Services.Terminal;
using Serilog;

namespace FleetMate.Core.Services.Tickets;

/// <summary>
/// Unsent comment and reply text, kept on disk as it is typed so a crash or a
/// restart never loses it, as the Mac does. One owner-only file per ticket
/// under <c>%LOCALAPPDATA%\&lt;edition&gt;\Tickets\Drafts\&lt;service&gt;\&lt;person&gt;</c>,
/// so a draft belongs to its edition, the signed-in account and the ticket.
/// Only the text is kept: a draft read back is Private, because showing a
/// requestor a staff note is worse than the reverse. A posted or cleared
/// draft deletes its file.
/// </summary>
public sealed class UnsentDraftStore
{
    private const long MaximumBytes = 4 * 1024 * 1024;
    private readonly string _directory;
    private readonly object _gate = new();

    public UnsentDraftStore(string directory) => _directory = directory;

    /// <summary>The store for one service and one confirmed signed-in person.</summary>
    public static UnsentDraftStore ForScope(string serviceUrl, Guid person, string? root = null)
    {
        if (person == Guid.Empty) throw new ArgumentException("A confirmed person is required.", nameof(person));
        return new UnsentDraftStore(Path.Combine(
            root ?? Path.Combine(AppEdition.Current.LocalAppDataDirectory, "Tickets", "Drafts"),
            TicketInboxReadStore.ServiceKey(serviceUrl), person.ToString("D")));
    }

    private sealed class Document
    {
        public string? Comment { get; set; }
        public Dictionary<int, string>? Replies { get; set; }
    }

    private string PathFor(int ticketId) => Path.Combine(_directory, $"{ticketId}.json");

    /// <summary>The comment left unsent on the ticket, or null.</summary>
    public string? Comment(int ticketId)
    {
        lock (_gate) return Read(ticketId).Comment;
    }

    /// <summary>Every reply left unsent under the ticket's entries, by entry id.</summary>
    public IReadOnlyDictionary<int, string> Replies(int ticketId)
    {
        lock (_gate) return new Dictionary<int, string>(Read(ticketId).Replies ?? new());
    }

    /// <summary>Keep the comment text, or forget it when it is blank.</summary>
    public void SetComment(int ticketId, string? text)
    {
        lock (_gate)
        {
            var document = Read(ticketId);
            var value = Blank(text) ? null : text;
            if (document.Comment == value) return;
            document.Comment = value;
            Write(ticketId, document);
        }
    }

    /// <summary>
    /// Mirror the open reply drafts: every entry listed is saved, and saved
    /// replies for this ticket's other entries in <paramref name="entryIds"/>
    /// are dropped.
    /// </summary>
    public void SetReplies(int ticketId, IReadOnlyDictionary<int, string> texts, IReadOnlyCollection<int> entryIds)
    {
        lock (_gate)
        {
            var document = Read(ticketId);
            var stored = document.Replies ?? new();
            var before = stored.ToDictionary(p => p.Key, p => p.Value);
            foreach (var id in entryIds.Where(id => !texts.ContainsKey(id))) stored.Remove(id);
            foreach (var (id, text) in texts)
            {
                if (Blank(text)) stored.Remove(id); else stored[id] = text;
            }
            if (stored.Count == before.Count && stored.All(p => before.TryGetValue(p.Key, out var old) && old == p.Value)) return;
            document.Replies = stored.Count == 0 ? null : stored;
            Write(ticketId, document);
        }
    }

    /// <summary>The same blank test the composer uses for a body with no words.</summary>
    private static bool Blank(string? text) => Models.Tickets.TdxComposerBody.IsBlank(text);

    private Document Read(int ticketId)
    {
        try
        {
            var path = PathFor(ticketId);
            if (!File.Exists(path)) return new();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaximumBytes) return new();
            return JsonSerializer.Deserialize<Document>(stream) ?? new();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[tickets] Unsent draft could not be read");
            return new();
        }
    }

    private void Write(int ticketId, Document document)
    {
        try
        {
            var path = PathFor(ticketId);
            if (document.Comment == null && (document.Replies == null || document.Replies.Count == 0))
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }
            var bytes = JsonSerializer.SerializeToUtf8Bytes(document);
            if (OperatingSystem.IsWindows())
            {
                PrivateFile.EnsureDirectory(_directory);
                PrivateFile.Write(path, bytes);
            }
            else
            {
                Directory.CreateDirectory(_directory);
                File.WriteAllBytes(path, bytes);
            }
        }
        catch (Exception ex)
        {
            // A draft that cannot be kept costs only the restart; typing goes on.
            Log.Warning(ex, "[tickets] Unsent draft could not be saved");
        }
    }
}
