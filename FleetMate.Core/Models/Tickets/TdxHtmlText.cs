using System.Text;

namespace FleetMate.Core.Models.Tickets;

/// <summary>
/// Text-level helpers for reading another person's HTML: entities,
/// attributes, link targets, bare-address detection, image sources and the
/// block-less fallback. Everything here scans in linear time, uses no regular
/// expressions, and never touches the network.
/// </summary>
internal static class TdxHtmlText
{
    // MARK: Entities

    private static readonly Dictionary<string, string> NamedEntities = new(StringComparer.Ordinal)
    {
        ["amp"] = "&", ["lt"] = "<", ["gt"] = ">", ["quot"] = "\"", ["apos"] = "'", ["nbsp"] = " ",
        ["ndash"] = "–", ["mdash"] = "—", ["hellip"] = "…", ["rsquo"] = "’", ["lsquo"] = "‘",
        ["rdquo"] = "”", ["ldquo"] = "“", ["bull"] = "•", ["copy"] = "©", ["reg"] = "®", ["trade"] = "™",
    };

    /// <summary>Decode HTML entities in one pass, so <c>&amp;amp;lt;</c> stays <c>&amp;lt;</c>.</summary>
    public static string DecodeEntities(string text)
    {
        if (text.IndexOf('&') < 0) return text;
        var sb = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '&')
            {
                var window = Math.Min(12, text.Length - i);
                var semi = text.IndexOf(';', i, window);
                if (semi > i + 1)
                {
                    var entity = text.AsSpan(i + 1, semi - i - 1);
                    if (TryDecodeEntity(entity, out var replacement))
                    {
                        sb.Append(replacement);
                        i = semi + 1;
                        continue;
                    }
                }
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    private static bool TryDecodeEntity(ReadOnlySpan<char> entity, out string replacement)
    {
        replacement = "";
        if (entity[0] == '#')
        {
            var digits = entity[1..];
            var hex = digits.Length > 0 && (digits[0] == 'x' || digits[0] == 'X');
            if (hex) digits = digits[1..];
            if (digits.IsEmpty) return false;
            long value = 0;
            foreach (var d in digits)
            {
                int digit = d >= '0' && d <= '9' ? d - '0'
                    : hex && d >= 'a' && d <= 'f' ? d - 'a' + 10
                    : hex && d >= 'A' && d <= 'F' ? d - 'A' + 10
                    : -1;
                if (digit < 0) return false;
                value = value * (hex ? 16 : 10) + digit;
                if (value > 0x10FFFF) return false;
            }
            if (value == 0 || (value >= 0xD800 && value <= 0xDFFF)) return false;
            replacement = char.ConvertFromUtf32((int)value);
            return true;
        }
        return NamedEntities.TryGetValue(entity.ToString(), out replacement!);
    }

    // MARK: Attributes

    /// <summary>
    /// An attribute's value from a tag body: double-quoted, single-quoted or
    /// unquoted. Names match as whole words, so <c>data-src</c> is not
    /// <c>src</c>, and text inside another attribute's quoted value is never
    /// read as an attribute. The value is returned as written, entities
    /// undecoded. Scans at most the first 4,000 characters, once.
    /// </summary>
    public static string? Attribute(string name, string attrs)
    {
        var n = Math.Min(attrs.Length, 4_000);
        var i = 0;
        while (i < n)
        {
            while (i < n && (char.IsWhiteSpace(attrs[i]) || attrs[i] == '/')) i++;
            var nameStart = i;
            while (i < n && !char.IsWhiteSpace(attrs[i]) && attrs[i] != '=' && attrs[i] != '/' && attrs[i] != '>'
                   && attrs[i] != '"' && attrs[i] != '\'')
            {
                i++;
            }
            var attrName = attrs.AsSpan(nameStart, i - nameStart);
            if (attrName.IsEmpty)
            {
                // A stray quote or '=' with no name: step over it.
                i++;
                continue;
            }
            while (i < n && char.IsWhiteSpace(attrs[i])) i++;
            if (i >= n || attrs[i] != '=') continue;
            i++;
            while (i < n && char.IsWhiteSpace(attrs[i])) i++;
            if (i >= n) break;

            string? value;
            if (attrs[i] == '"' || attrs[i] == '\'')
            {
                var quote = attrs[i];
                var close = attrs.IndexOf(quote, i + 1, n - i - 1);
                if (close < 0) break;
                value = attrs.Substring(i + 1, close - i - 1);
                i = close + 1;
            }
            else
            {
                var start = i;
                while (i < n && !char.IsWhiteSpace(attrs[i]) && attrs[i] != '"' && attrs[i] != '\'' && attrs[i] != '>') i++;
                value = attrs.Substring(start, i - start);
            }
            if (attrName.Equals(name, StringComparison.OrdinalIgnoreCase)) return value;
        }
        return null;
    }

    // MARK: Links

    private static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

    /// <summary>The URI scheme a string starts with, or null when it has none.</summary>
    private static string? SchemeOf(string s)
    {
        if (s.Length == 0 || !IsAsciiLetter(s[0])) return null;
        for (var i = 1; i < s.Length; i++)
        {
            var c = s[i];
            if (c == ':') return s[..i].ToLowerInvariant();
            if (!(IsAsciiLetter(c) || (c >= '0' && c <= '9') || c == '+' || c == '-' || c == '.')) return null;
        }
        return null;
    }

    private static bool IsWebRoot(Uri? root) =>
        root is { IsAbsoluteUri: true } && (root.Scheme == Uri.UriSchemeHttp || root.Scheme == Uri.UriSchemeHttps)
        && !string.IsNullOrEmpty(root.Host);

    private static Uri? Web(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        return string.IsNullOrEmpty(uri.Host) ? null : uri;
    }

    private static Uri? Relative(string text, Uri? webRoot)
    {
        if (text.StartsWith("//", StringComparison.Ordinal)) return Web("https:" + text);
        if (!IsWebRoot(webRoot)) return null;
        var rooted = webRoot!.AbsoluteUri.EndsWith('/') ? webRoot : new Uri(webRoot.AbsoluteUri + "/");
        if (!Uri.TryCreate(rooted, text, out var resolved)) return null;
        return Web(resolved.AbsoluteUri);
    }

    /// <summary>
    /// An <c>&lt;a href&gt;</c> target worth making clickable: http(s) or
    /// mailto only. A relative href resolves against the web root.
    /// </summary>
    public static Uri? LinkTarget(string href, Uri? webRoot)
    {
        var trimmed = href.Trim();
        if (trimmed.Length == 0 || trimmed[0] == '#') return null;
        var scheme = SchemeOf(trimmed);
        if (scheme is not null)
        {
            if (scheme == "http" || scheme == "https") return Web(trimmed);
            if (scheme == "mailto")
            {
                return Uri.TryCreate(trimmed, UriKind.Absolute, out var mail) && mail.Scheme == Uri.UriSchemeMailto
                    ? mail
                    : null;
            }
            return null;
        }
        return Relative(trimmed, webRoot);
    }

    // MARK: Bare addresses

    /// <summary>
    /// Split plain text into pieces, linking web addresses and email
    /// addresses the way the TeamDynamix web client does. Only http(s) and
    /// mailto links are made. Scans tokens once, left to right.
    /// </summary>
    public static List<(string Text, Uri? Link)> LinkRuns(string text)
    {
        var pieces = new List<(string, Uri?)>();
        if (text.Length == 0) return pieces;

        var cursor = 0;
        var i = 0;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i])) { i++; continue; }
            var tokenStart = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
            var tokenEnd = i;

            // Skip tokens that cannot be an address without looking at them closely.
            if (tokenEnd - tokenStart < 4 || tokenEnd - tokenStart > 2_048) continue;

            var start = tokenStart;
            var end = tokenEnd;
            while (start < end && "([{<\"'".Contains(text[start])) start++;
            while (end > start && IsTrailingPunctuation(text, start, end)) end--;
            if (end - start < 4) continue;

            var candidate = text.Substring(start, end - start);
            var link = AddressTarget(candidate);
            if (link is null) continue;

            if (start > cursor) pieces.Add((text.Substring(cursor, start - cursor), null));
            pieces.Add((candidate, link));
            cursor = end;
        }
        if (cursor < text.Length) pieces.Add((text.Substring(cursor), null));
        return pieces;
    }

    private static bool IsTrailingPunctuation(string text, int start, int end)
    {
        var c = text[end - 1];
        if (".,;:!?>}]\"'".Contains(c)) return true;
        if (c != ')') return false;
        var open = 0;
        var close = 0;
        for (var i = start; i < end; i++)
        {
            if (text[i] == '(') open++;
            else if (text[i] == ')') close++;
        }
        return close > open;
    }

    private static Uri? AddressTarget(string candidate)
    {
        if (candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return Web(candidate);
        }
        if (candidate.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            if (candidate.Length < 6 || !char.IsAsciiLetterOrDigit(candidate[4])) return null;
            var web = Web("http://" + candidate);
            return web is not null && web.Host.Contains('.') && !web.Host.EndsWith('.') ? web : null;
        }
        var address = candidate.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? candidate[7..] : candidate;
        if (!IsEmailAddress(address)) return null;
        return Uri.TryCreate("mailto:" + address, UriKind.Absolute, out var mail) ? mail : null;
    }

    private static bool IsEmailAddress(string s)
    {
        var at = s.IndexOf('@');
        if (at < 1 || at != s.LastIndexOf('@') || at > 64) return false;
        for (var i = 0; i < at; i++)
        {
            var c = s[i];
            if (!(IsAsciiLetter(c) || (c >= '0' && c <= '9') || "._%+-'".Contains(c))) return false;
        }
        var domain = s.AsSpan(at + 1);
        var labels = 0;
        var labelStart = 0;
        for (var i = 0; i <= domain.Length; i++)
        {
            if (i < domain.Length && domain[i] != '.') continue;
            var label = domain[labelStart..i];
            if (label.IsEmpty || label[0] == '-' || label[^1] == '-') return false;
            foreach (var c in label)
            {
                if (!(IsAsciiLetter(c) || (c >= '0' && c <= '9') || c == '-')) return false;
            }
            labels++;
            labelStart = i + 1;
            if (i == domain.Length)
            {
                if (label.Length < 2) return false;
                foreach (var c in label) if (!IsAsciiLetter(c)) return false;
            }
        }
        return labels >= 2;
    }

    // MARK: Images

    /// <summary>The largest inline image accepted, decoded.</summary>
    public const int MaxInlineBytes = 20 * 1024 * 1024;

    /// <summary>
    /// Turn an <c>&lt;img src&gt;</c> into something loadable, or null when
    /// it is not: <c>cid:</c>, <c>file:</c>, <c>javascript:</c> and anything
    /// else that is not http(s) or <c>data:image/…</c>. Protocol-relative
    /// becomes https; a relative path resolves against the web root.
    /// </summary>
    public static TdxImageSource? ResolveImage(string rawSrc, Uri? webRoot)
    {
        var src = rawSrc.Trim();
        if (src.Length == 0) return null;
        if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return DecodeDataUri(src);

        var scheme = SchemeOf(src);
        if (scheme is not null)
        {
            return scheme is "http" or "https" && Web(src) is { } remote ? TdxImageSource.Remote(remote) : null;
        }
        return Relative(src, webRoot) is { } resolved ? TdxImageSource.Remote(resolved) : null;
    }

    private static TdxImageSource? DecodeDataUri(string uri)
    {
        var comma = uri.IndexOf(',');
        if (comma < 5) return null;
        var header = uri[5..comma];
        var payload = uri[(comma + 1)..];
        var parts = header.Split(';').Select(p => p.Trim()).ToArray();
        var mime = parts[0].ToLowerInvariant();
        if (!mime.StartsWith("image/", StringComparison.Ordinal)) return null;
        var isBase64 = parts.Skip(1).Any(p => p.Equals("base64", StringComparison.OrdinalIgnoreCase));

        byte[] data;
        if (isBase64)
        {
            var compact = new StringBuilder(payload.Length);
            for (var i = 0; i < payload.Length; i++)
            {
                var c = payload[i];
                if (c == '%' && i + 2 < payload.Length)
                {
                    var code = payload.Substring(i, 3).ToUpperInvariant();
                    if (code == "%2B") { compact.Append('+'); i += 2; continue; }
                    if (code == "%2F") { compact.Append('/'); i += 2; continue; }
                    if (code == "%3D") { compact.Append('='); i += 2; continue; }
                }
                if (IsAsciiLetter(c) || (c >= '0' && c <= '9') || c == '+' || c == '/' || c == '=') compact.Append(c);
            }
            try
            {
                data = Convert.FromBase64String(compact.ToString());
            }
            catch (FormatException)
            {
                return null;
            }
        }
        else
        {
            data = Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
        }
        if (data.Length == 0 || data.Length > MaxInlineBytes) return null;
        return TdxImageSource.Inline(data, mime);
    }

    // MARK: Block-less fallback

    /// <summary>See <see cref="TdxRichBody.FallbackPlainText"/>.</summary>
    public static string FallbackPlainText(string html)
    {
        var sb = new StringBuilder(html.Length);
        var i = 0;
        while (i < html.Length)
        {
            var c = html[i];
            if (c != '<')
            {
                sb.Append(c);
                i++;
                continue;
            }
            var gt = html.IndexOf('>', i + 1);
            if (gt < 0)
            {
                // No later '>' exists, so nothing after this can be a tag.
                sb.Append(html, i, html.Length - i);
                break;
            }
            if (gt == i + 1)
            {
                sb.Append('<');
                i++;
                continue;
            }
            sb.Append(Replacement(html.AsSpan(i + 1, gt - i - 1)));
            i = gt + 1;
        }

        var text = sb.ToString().Replace("&nbsp;", "\u00A0");
        text = DecodeEntities(text).Replace('\u00A0', ' ');
        return TidyLines(text).Trim();
    }

    private static readonly string[] ClosingBlockTags =
        ["p", "div", "li", "tr", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "table", "blockquote", "pre"];

    /// <summary>What a tag becomes in the fallback: a line break, a bullet or nothing.</summary>
    private static string Replacement(ReadOnlySpan<char> tag)
    {
        if (tag[0] == '/')
        {
            var name = tag[1..].TrimEnd();
            foreach (var block in ClosingBlockTags)
            {
                if (name.Equals(block, StringComparison.OrdinalIgnoreCase)) return "\n";
            }
            return "";
        }
        if (StartsWithName(tag, "br"))
        {
            var rest = tag[2..].TrimStart();
            return rest.IsEmpty || rest.SequenceEqual("/") ? "\n" : "";
        }
        if (StartsWithName(tag, "ul") || StartsWithName(tag, "ol")) return IsNameThenSpace(tag) ? "\n" : "";
        if (StartsWithName(tag, "li")) return IsNameThenSpace(tag) ? "• " : "";
        return "";
    }

    private static bool StartsWithName(ReadOnlySpan<char> tag, string name) =>
        tag.Length >= name.Length && tag[..name.Length].Equals(name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Two-letter tag name followed by the end or whitespace.</summary>
    private static bool IsNameThenSpace(ReadOnlySpan<char> tag) => tag.Length == 2 || char.IsWhiteSpace(tag[2]);

    /// <summary>Drop spaces and tabs before a newline and cap blank lines at one.</summary>
    private static string TidyLines(string text)
    {
        var sb = new StringBuilder(text.Length);
        var pendingStart = -1;
        var newlines = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == ' ' || c == '\t')
            {
                if (pendingStart < 0) pendingStart = i;
                continue;
            }
            if (c == '\n')
            {
                pendingStart = -1;
                newlines++;
                if (newlines <= 2) sb.Append('\n');
                continue;
            }
            if (pendingStart >= 0)
            {
                sb.Append(text, pendingStart, i - pendingStart);
                pendingStart = -1;
            }
            newlines = 0;
            sb.Append(c);
        }
        if (pendingStart >= 0) sb.Append(text, pendingStart, text.Length - pendingStart);
        return sb.ToString();
    }
}
