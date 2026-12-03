using System.Diagnostics;
using FleetMate.Core.Links;
using Serilog;

namespace FleetMate.Core.Links;

/// <summary>
/// Opens web pages in the default browser. Every "Open in Browser" goes through
/// here so Azure DevOps pages carry <c>fleetmate=browser</c> and a managed link
/// extension does not hand them straight back (<see cref="BrowserLink"/>).
/// </summary>
/// <remarks>
/// The addresses come from tickets, work items, pull requests and pages other
/// people wrote, and the shell runs whatever it is handed: a file path, a
/// network share or another program's link scheme. So only a web address is
/// opened, and anything else is refused (<see cref="IsWeb"/>).
/// </remarks>
public static class ExternalBrowser
{
    /// <summary>Open <paramref name="url"/>; false when there is none or the shell refused it.</summary>
    public static bool Open(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!IsWeb(url))
        {
            Log.Warning("Refused to open a link that is not a web address");
            return false;
        }
        var target = BrowserLink.ForBrowser(url.Trim());
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not open {Url} in the browser", target);
            return false;
        }
    }

    /// <summary>
    /// True for an absolute http or https address with a host and no embedded
    /// sign-in. File paths, network shares and every other scheme are not web
    /// addresses.
    /// </summary>
    public static bool IsWeb(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var parsed)
        && (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp)
        && !parsed.IsUnc && !parsed.IsFile
        && !string.IsNullOrEmpty(parsed.Host) && string.IsNullOrEmpty(parsed.UserInfo);

    public static bool Open(Uri? url) => url != null && Open(url.AbsoluteUri);
}
