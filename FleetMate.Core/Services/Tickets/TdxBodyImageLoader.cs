using System.Net;
using System.Net.Sockets;
using System.Net.Http.Headers;
using FleetMate.Core.Models.Tickets;
using Serilog;

namespace FleetMate.Core.Services.Tickets;

/// <summary>The image could not be loaded, and why; the message is safe to show.</summary>
public sealed class TdxBodyImageException(string message) : Exception(message);

/// <summary>An image fetched for a ticket body: its bytes and the type they sniffed as.</summary>
public sealed record TdxBodyImageData(byte[] Bytes, TdxImageType Type);

/// <summary>
/// Fetches an image a ticket body refers to, as FleetMate for Mac does. An
/// image on the TeamDynamix host goes with the signed-in session (the bearer
/// token) over https only, and may redirect only within that host: every hop
/// is checked before it is followed, so the token never leaves it. An image
/// anywhere else loads anonymously, only from a public https host, with no
/// cookies or credentials; the caller decides whether the person agreed to
/// load it. The body is read as a stream and abandoned once it passes the size
/// limit, a declared length over the limit is refused before any is read, and
/// the bytes must sniff as an image: a sign-in page served in its place is an
/// error, not a picture. Redirects are followed by hand, at most five.
/// </summary>
public sealed class TdxBodyImageLoader : IDisposable
{
    public const int MaxRedirects = 5;

    private readonly Uri? _tdxBase;
    private readonly Func<Task<string?>> _token;
    private readonly HttpClient _session;
    private readonly HttpClient _external;
    private readonly Func<string, IReadOnlyList<IPAddress>?> _resolve;
    private readonly Dictionary<string, TdxBodyImageData> _cache = new();
    private readonly LinkedList<string> _order = new();
    private long _cached;
    private readonly object _gate = new();

    /// <summary>The largest image a body may pull down.</summary>
    public int ByteLimit { get; set; } = 25 * 1024 * 1024;

    /// <summary>The most pixels a picture may have, so a small file that unpacks to a huge bitmap is refused.</summary>
    public long PixelLimit { get; set; } = 50_000_000;

    private const long CacheBytes = 64L * 1024 * 1024;

    /// <param name="tdxBase">The TeamDynamix address; only its host and port may be sent the session.</param>
    /// <param name="token">Reads the current bearer token; null when nobody is signed in.</param>
    /// <param name="handler">Tests pass a handler that answers in place of the network. It must not follow redirects.</param>
    /// <param name="resolve">Looks a host up before an off-host fetch; tests pass a canned answer.</param>
    public TdxBodyImageLoader(Uri? tdxBase, Func<Task<string?>> token, HttpMessageHandler? handler = null,
        Func<string, IReadOnlyList<IPAddress>?>? resolve = null)
    {
        _tdxBase = tdxBase;
        _token = token;
        _resolve = resolve ?? SystemResolve;
        // Two clients that never share a connection: the one that sends the
        // session goes only to the TeamDynamix host, which the operator
        // configured and which may be internal; the other reaches anything a
        // comment names, so its sockets are made by ConnectCheckedAsync.
        _session = new HttpClient(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        }) { Timeout = TimeSpan.FromSeconds(30) };
        _external = handler != null ? _session : new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            Credentials = null,
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            ConnectCallback = async (context, ct) => await ConnectCheckedAsync(context.DnsEndPoint, _resolve, ConnectSocketAsync, ct),
        }) { Timeout = TimeSpan.FromSeconds(30) };
    }

    /// <summary>
    /// Make the connection for an off-host image. The host is resolved here,
    /// at connection time, and refused if ANY address it returns is local
    /// (loopback, private, link-local, unique-local, carrier-grade NAT,
    /// multicast, unspecified, including IPv4-mapped IPv6); the socket then
    /// goes to one of the exact addresses that were checked, so a host that
    /// answers public first and internal second cannot steer it. TLS still
    /// validates against the host name.
    /// </summary>
    internal static async Task<Stream> ConnectCheckedAsync(DnsEndPoint endpoint,
        Func<string, IReadOnlyList<IPAddress>?> resolve,
        Func<IPAddress, int, CancellationToken, Task<Stream>> connect, CancellationToken ct)
    {
        var host = endpoint.Host.Trim('[', ']');
        var addresses = IPAddress.TryParse(host, out var literal) ? new[] { literal } : resolve(host)?.ToArray();
        if (addresses is not { Length: > 0 } || addresses.Any(TdxImageAuthPolicy.IsLocalAddress))
            throw new HttpRequestException("The host does not resolve only to public addresses.");
        Exception? last = null;
        foreach (var address in addresses)
        {
            try { return await connect(address, endpoint.Port, ct); }
            catch (Exception ex) when (ex is SocketException or IOException) { last = ex; }
        }
        throw new HttpRequestException("The host could not be reached.", last);
    }

    private static async Task<Stream> ConnectSocketAsync(IPAddress address, int port, CancellationToken ct)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static IReadOnlyList<IPAddress>? SystemResolve(string host)
    {
        try { return Dns.GetHostAddresses(host); }
        catch (Exception) { return null; }
    }

    public async Task<TdxBodyImageData> FetchAsync(Uri url, CancellationToken ct = default)
    {
        var key = url.AbsoluteUri;
        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var hit)) return hit;
        }

        var credentialed = TdxImageAuthPolicy.SendsCredentials(url, _tdxBase);
        if (!credentialed) await RequireExternalAsync(url, ct);
        else if (string.IsNullOrEmpty(await _token())) throw new TdxBodyImageException("Sign in to TeamDynamix to see this image.");

        var current = url;
        for (var hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
            if (credentialed) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _token());

            using var response = await (credentialed ? _session : _external).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (hop >= MaxRedirects || response.Headers.Location is not { } location)
                    throw new TdxBodyImageException("The image address redirected too many times.");
                var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                var allowed = credentialed
                    ? TdxImageAuthPolicy.MayFollowRedirect(next, _tdxBase)
                    : TdxImageAuthPolicy.MayLoadExternal(next, _resolve);
                if (!allowed) throw new TdxBodyImageException("The image redirected somewhere it may not be loaded from.");
                current = next;
                continue;
            }

            if (!response.IsSuccessStatusCode)
                throw new TdxBodyImageException($"The server answered {(int)response.StatusCode}.");
            if (response.Content.Headers.ContentLength is { } declared && declared > ByteLimit)
                throw new TdxBodyImageException("The image is too large to show.");

            var bytes = await ReadLimitedAsync(response.Content, ct);
            var contentType = response.Content.Headers.ContentType?.MediaType;
            if (!TdxImageAuthPolicy.LooksLikeImage(bytes, contentType) || TdxImageTypes.Sniff(bytes) is not { } type)
            {
                Log.Warning("[tickets] A body image was not an image ({Type}, {Length} bytes)", contentType ?? "no type", bytes.Length);
                throw new TdxBodyImageException("The address did not return a picture.");
            }
            if (TdxImageTypes.PixelSize(bytes) is { } size && size.Width * size.Height > PixelLimit)
                throw new TdxBodyImageException("The image has too many pixels to show.");

            var data = new TdxBodyImageData(bytes, type);
            Remember(key, data);
            return data;
        }
    }

    private async Task RequireExternalAsync(Uri url, CancellationToken ct)
    {
        if (!TdxImageAuthPolicy.MayLoadExternal(url)) throw new TdxBodyImageException("Only https images from public sites load.");
        var allowed = await Task.Run(() => TdxImageAuthPolicy.MayLoadExternal(url, _resolve), ct);
        if (!allowed) throw new TdxBodyImageException("Only https images from public sites load.");
    }

    private async Task<byte[]> ReadLimitedAsync(HttpContent content, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > ByteLimit) throw new TdxBodyImageException("The image is too large to show.");
        }
        return buffer.ToArray();
    }

    private void Remember(string key, TdxBodyImageData data)
    {
        lock (_gate)
        {
            if (data.Bytes.Length > CacheBytes / 4 || _cache.ContainsKey(key)) return;
            _cache[key] = data;
            _order.AddLast(key);
            _cached += data.Bytes.Length;
            while (_cached > CacheBytes && _order.First is { } oldest)
            {
                _order.RemoveFirst();
                if (_cache.Remove(oldest.Value, out var gone)) _cached -= gone.Bytes.Length;
            }
        }
    }

    public void Dispose()
    {
        _session.Dispose();
        if (!ReferenceEquals(_session, _external)) _external.Dispose();
    }
}
