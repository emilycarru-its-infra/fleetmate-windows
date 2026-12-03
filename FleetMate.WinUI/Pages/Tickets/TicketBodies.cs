using FleetMate.Core.Models.Tickets;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>Where ticket bodies are parsed and drawn: the tenant's web root, so a relative link or image source resolves against it.</summary>
public static class TicketBodies
{
    /// <summary>The TeamDynamix web root, or null when there is none (demo mode, or not set up).</summary>
    public static Uri? WebRoot =>
        App.Services.Config?.Tdx?.GetWebRootUrl() is { Length: > 0 } root && Uri.TryCreate(root + "/", UriKind.Absolute, out var uri)
            ? uri
            : null;

    /// <summary>A body as formatted blocks, or null when it is too large or too deeply nested to trust, so the plain text shows.</summary>
    public static TdxRichBody? Parse(string? html) =>
        string.IsNullOrWhiteSpace(html) ? null : TdxRichBody.Parse(html, WebRoot);

    /// <summary>A description or entry body as plain text, for copying, quoting and the fallback.</summary>
    public static string PlainText(string? html) => TdxRichBody.PlainTextFromHtml(html, WebRoot);
}
