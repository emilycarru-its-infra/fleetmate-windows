using System.Text;

namespace FleetMate.Core.Services.Teams;

/// <summary>
/// What the Copy commands put on the clipboard: a message, a whole thread, or a result's preview,
/// as plain text or as Markdown. Everything copied came from other people's posts, so names and
/// text lose control characters first, Markdown escapes the text rather than trusting it, and a
/// link is included only when <see cref="TeamsLinkPolicy"/> allows it.
/// </summary>
public static class TeamsThreadCopy
{
    public static string Message(TeamsMessage message, IReadOnlyList<string> allowedHosts, bool markdown = false)
    {
        var who = TeamsText.OneLine(message.AuthorDisplayName ?? "Unknown author");
        var when = TeamsText.LocalTime(message.CreatedAt);
        var lines = new List<string>
        {
            markdown ? $"**{Escape(who)}** · {Escape(when)}" : $"{who} · {when}",
            "",
        };
        var body = Body(message.Text);
        lines.Add(markdown ? Escape(body) : body);
        foreach (var attachment in message.Attachments)
        {
            var name = TeamsText.OneLine(attachment.Name);
            if (TeamsLinkPolicy.SafeUri(attachment.Url, allowedHosts) is { } url)
                lines.Add(markdown ? $"[{Escape(name)}](<{url.AbsoluteUri}>)" : $"{name}: {url.AbsoluteUri}");
            else
                lines.Add(markdown ? Escape(name) : name);
        }
        if (TeamsLinkPolicy.SafeUri(message.WebUrl, allowedHosts) is { } source)
        {
            lines.Add("");
            lines.Add(markdown ? $"[Source](<{source.AbsoluteUri}>)" : $"Source: {source.AbsoluteUri}");
        }
        return string.Join("\n", lines);
    }

    public static string Thread(TeamsThread thread, IReadOnlyList<string> allowedHosts, bool markdown = false)
    {
        var subject = TeamsText.OneLine(thread.Subject);
        var title = subject.Length == 0 ? "Teams thread" : subject;
        var location = $"{TeamsText.OneLine(thread.TeamName)} › {TeamsText.OneLine(thread.ChannelName)}";
        var parts = new List<string> { markdown ? "# " + Escape(title) : title, markdown ? Escape(location) : location };
        if (TeamsLinkPolicy.SafeUri(thread.WebUrl, allowedHosts) is { } url)
            parts.Add(markdown ? $"[Open in Teams](<{url.AbsoluteUri}>)" : $"Source: {url.AbsoluteUri}");
        parts.AddRange(thread.Messages.Select(m => Message(m, allowedHosts, markdown)));
        return string.Join("\n\n", parts);
    }

    /// <summary>A search result as a few lines: its title, the start of the post and its source.</summary>
    public static string Preview(TeamsSearchHit hit, IReadOnlyList<string> allowedHosts)
    {
        var text = TeamsText.OneLine(string.IsNullOrWhiteSpace(hit.Subject) ? FirstLine(hit.Snippet) : hit.Subject);
        if (text.Length == 0) text = "(no text)";
        var result = text + "\n" + Body(hit.Snippet);
        if (TeamsLinkPolicy.SafeUri(hit.WebUrl, allowedHosts) is { } url) result += "\nSource: " + url.AbsoluteUri;
        return result;
    }

    /// <summary>Message text with control characters removed, line breaks and tabs kept.</summary>
    public static string Body(string? text) => TeamsText.TerminalSafe(text).Trim();

    private static string FirstLine(string? text) => (text ?? "").Split('\n', 2)[0];

    private static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '\\' or '`' or '*' or '_' or '[' or ']' or '#' or '|' or '~':
                    sb.Append('\\').Append(c);
                    break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }
}
