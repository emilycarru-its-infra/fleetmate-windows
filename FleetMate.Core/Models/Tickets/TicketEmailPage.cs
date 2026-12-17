using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using FleetMate.Core.Links;

namespace FleetMate.Core.Models.Tickets;

/// <summary>What the email under an Inbox row may do with a navigation it attempts.</summary>
public enum TicketEmailNavigation
{
    /// <summary>Let it happen: the page's own first load.</summary>
    Allow,

    /// <summary>Refuse it: a refresh, a form, a frame, or any later navigation.</summary>
    Cancel,

    /// <summary>Refuse it in the view and open the address in the browser.</summary>
    OpenInBrowser,
}

/// <summary>
/// An Inbox comment drawn as an email, and the rules for the browser view that
/// shows it. The comment is untrusted HTML, so the page carries a policy that
/// allows no scripts, frames, forms or fetches (only its own inline styles,
/// inline images and images from the TeamDynamix origin, remote images only when the
/// reader asks for them for that one email, and no change of base address), the view holds scripts, downloads, new
/// windows, host objects and developer tools off, and a link opens only in the
/// browser and only when <see cref="ExternalBrowser.IsWeb"/> accepts it.
/// Remote images are off by default, as the Mac does for ticket text.
/// </summary>
public static class TicketEmailPage
{
    /// <summary>
    /// The page's policy. Images are off for remote sites, because a commenter
    /// could plant a tracking pixel that fires when the email opens: only inline
    /// images and the configured TeamDynamix origin load, until the reader asks
    /// for remote images for this one email.
    /// </summary>
    public static string Policy(string? trustedOrigin, bool remoteImages)
    {
        var images = remoteImages ? "data: https:" : TrustedOrigin(trustedOrigin) is { } origin ? $"data: {origin}" : "data:";
        return $"default-src 'none'; img-src {images}; style-src 'unsafe-inline'; font-src data:; form-action 'none'; frame-src 'none'; base-uri 'none'";
    }

    private static readonly Regex HostName = new(@"^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?$", RegexOptions.Compiled);
    private static readonly Regex ImageSource = new(@"<img\b[^>]*?\bsrc\s*=\s*[""']?\s*(https?:[^""'\s>]*)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// The origin (https, host, port) built from a parsed address, or null when
    /// the address is not a plain https one. It is rebuilt from its parts, never
    /// the configured text, so nothing in it can add to the policy.
    /// </summary>
    public static string? TrustedOrigin(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured) || !Uri.TryCreate(configured.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) || uri.IsUnc || !HostName.IsMatch(uri.IdnHost)) return null;
        return uri.IsDefaultPort ? $"https://{uri.IdnHost}" : $"https://{uri.IdnHost}:{uri.Port.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>Whether the comment carries images from sites other than the trusted origin, which stay off until asked for.</summary>
    public static bool HasRemoteImages(TicketInboxItem item, string? trustedOrigin)
    {
        if (string.IsNullOrEmpty(item.BodyHtml)) return false;
        var trusted = TrustedOrigin(trustedOrigin);
        foreach (Match match in ImageSource.Matches(item.BodyHtml))
        {
            var source = WebUtility.HtmlDecode(match.Groups[1].Value);
            if (trusted == null || !Uri.TryCreate(source, UriKind.Absolute, out var uri)
                || !string.Equals(uri.GetLeftPart(UriPartial.Authority), trusted, StringComparison.OrdinalIgnoreCase)
                || uri.Scheme != Uri.UriSchemeHttps) return true;
        }
        return false;
    }

    /// <summary>
    /// Whether the view may fetch <paramref name="uri"/>, the same rule the page's
    /// policy states, held again at the browser so it does not rest on the tag.
    /// </summary>
    public static bool AllowsRequest(string? uri, string? trustedOrigin, bool remoteImages)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme is "data" or "about") return true;
        if (parsed.Scheme != Uri.UriSchemeHttps) return false;
        if (remoteImages) return true;
        return TrustedOrigin(trustedOrigin) is { } trusted
            && string.Equals(parsed.GetLeftPart(UriPartial.Authority), trusted, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The page for one comment: the policy first, then who wrote it, when and
    /// on which ticket, then the comment. A comment saved without its HTML
    /// shows its plain text.
    /// </summary>
    public static string Build(TicketInboxItem item, string? dateText, string? trustedOrigin = null, bool remoteImages = false)
    {
        var body = string.IsNullOrWhiteSpace(item.BodyHtml)
            ? $"<div class=\"plain\">{WebUtility.HtmlEncode(item.Body ?? "")}</div>"
            : item.BodyHtml!;
        var title = WebUtility.HtmlEncode(item.TicketTitle ?? "Untitled");
        var author = WebUtility.HtmlEncode(TicketInboxRowText.Author(item));
        var when = string.IsNullOrWhiteSpace(dateText) ? "" : $" &middot; {WebUtility.HtmlEncode(dateText)}";
        var privateNote = item.IsPrivate ? " &middot; Private" : "";
        return $$"""
            <!doctype html><html><head><meta http-equiv="Content-Security-Policy" content="{{Policy(trustedOrigin, remoteImages)}}"><meta charset="utf-8">
            <meta name="color-scheme" content="light dark">
            <style>
            html { color-scheme: light dark; }
            body { font: 13px "Segoe UI Variable Text", "Segoe UI", sans-serif; margin: 8px 4px; color: CanvasText; background: transparent; word-wrap: break-word; overflow-wrap: anywhere; }
            .head { margin-bottom: 8px; padding-bottom: 6px; border-bottom: 1px solid GrayText; color: GrayText; font-size: 12px; }
            .head b { color: CanvasText; font-weight: 600; }
            .plain { white-space: pre-wrap; }
            img { max-width: 100%; height: auto; }
            a { color: LinkText; }
            p:first-child { margin-top: 0; }
            </style></head><body>
            <div class="head"><b>{{author}}</b>{{when}}{{privateNote}}<br>#{{item.TicketId}} &middot; {{title}}</div>
            {{body}}
            </body></html>
            """;
    }

    /// <summary>
    /// What to do with a navigation. Only the page's own load, once, is allowed.
    /// A click on an address the web check accepts goes to the browser; every
    /// other navigation, scripted or not, is refused.
    /// </summary>
    public static TicketEmailNavigation Decide(string? uri, bool initialLoadPending, bool userInitiated)
    {
        if (userInitiated) return ExternalBrowser.IsWeb(uri) ? TicketEmailNavigation.OpenInBrowser : TicketEmailNavigation.Cancel;
        return initialLoadPending ? TicketEmailNavigation.Allow : TicketEmailNavigation.Cancel;
    }

    /// <summary>The tallest the email grows before it scrolls inside its own view.</summary>
    public const double MaxHeight = 420;

    /// <summary>The view's height for a page of <paramref name="contentHeight"/>, kept between a line and <see cref="MaxHeight"/>.</summary>
    public static double FitHeight(double contentHeight) =>
        double.IsFinite(contentHeight) ? Math.Clamp(Math.Ceiling(contentHeight), 48, MaxHeight) : 120;

    /// <summary>The script that measures the page; it runs from the app, so it works with page scripts off.</summary>
    public const string MeasureScript = "Math.max(document.body.scrollHeight, document.documentElement.scrollHeight)";

    public static double ParseMeasured(string? json) =>
        double.TryParse(json, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : double.NaN;
}

/// <summary>Where the Inbox's comment sits in a ticket's Activity once the ticket opens.</summary>
public static class TicketFeedFocus
{
    /// <summary>
    /// The filter to show <paramref name="feedId"/> under: the current one when
    /// it already shows the comment, otherwise the first of Comments, Activity
    /// and All that does. Null when the ticket's feed does not hold the comment
    /// among its newest entries.
    /// </summary>
    public static TicketFeedFilter? FilterFor(IReadOnlyList<TdxFeedEntry> feed, int feedId, TicketFeedFilter current)
    {
        foreach (var filter in new[] { current, TicketFeedFilter.Comments, TicketFeedFilter.Activity, TicketFeedFilter.All })
            if (Shows(feed, filter, feedId)) return filter;
        return null;
    }

    /// <summary>Whether <paramref name="filter"/> lists the comment, or the thread it is a reply in, within the newest entries it shows.</summary>
    public static bool Shows(IReadOnlyList<TdxFeedEntry> feed, TicketFeedFilter filter, int feedId) =>
        TicketFeedView.Filter(feed, filter).Take(TicketFeedView.MaxShown)
            .Any(e => e.Id == feedId || e.ReplyList.Any(r => r.Id == feedId));
}
