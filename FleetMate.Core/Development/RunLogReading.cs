using System.Text;

namespace FleetMate.Core.Development;

/// <summary>Reading a log of any size without holding all of it: the tail is what is kept.</summary>
public static class RunLogReading
{
    /// <summary>The most of one log kept, in characters; a longer one keeps its end, where a failure is.</summary>
    public const int Limit = 4_000_000;

    /// <summary>The most of a log put in the raw view's text box, which is slow far beyond this; Copy keeps all of it.</summary>
    public const int RawViewLimit = 400_000;

    public const string Cut = "… the start of this log was cut; use Open in Browser for the whole of it.\n";

    /// <summary>Reads <paramref name="reader"/> to its end and keeps the last <paramref name="limit"/> characters, from a whole line.</summary>
    public static async Task<string> TailAsync(TextReader reader, int limit = Limit, CancellationToken ct = default)
    {
        var kept = new StringBuilder();
        var buffer = new char[16 * 1024];
        var cut = false;
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            kept.Append(buffer, 0, read);
            // Trim in big steps so a long log is not shifted on every read.
            if (kept.Length > limit * 2)
            {
                kept.Remove(0, kept.Length - limit);
                cut = true;
            }
        }
        return Finish(kept.ToString(), limit, cut);
    }

    /// <summary>The last <paramref name="limit"/> characters of <paramref name="text"/>, starting on a whole line.</summary>
    public static string Tail(string text, int limit = Limit) => Finish(text, limit, false);

    private static string Finish(string text, int limit, bool cut)
    {
        if (text.Length > limit)
        {
            text = text[^limit..];
            cut = true;
        }
        if (!cut) return text;
        var newline = text.IndexOf('\n');
        return Cut + (newline >= 0 && newline < text.Length - 1 ? text[(newline + 1)..] : text);
    }
}
