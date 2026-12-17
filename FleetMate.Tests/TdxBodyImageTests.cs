using System.Net;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// Images in ticket bodies: which requests carry the session, which hosts may
/// be loaded, and what the fetch accepts. Every host is example.edu or a
/// documentation address, and nothing here reaches a network.
/// </summary>
public class TdxBodyImageTests
{
    private static readonly Uri Base = new("https://tickets.example.edu/TDWebApi/");
    private static readonly byte[] Png = PngOf(40, 30);

    private static byte[] PngOf(uint width, uint height)
    {
        var bytes = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 }.CopyTo(bytes, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), height);
        return bytes;
    }

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Image(byte[] bytes, string type = "image/png") =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) { Headers = { { "Content-Type", type } } } };

    private static HttpResponseMessage Redirect(string to) =>
        new(HttpStatusCode.Found) { Headers = { Location = new Uri(to) } };

    private static TdxBodyImageLoader Loader(Stub stub, Func<string, IReadOnlyList<IPAddress>?>? resolve = null) =>
        new(Base, () => Task.FromResult<string?>("token-value"), stub, resolve ?? (_ => new[] { IPAddress.Parse("93.184.216.34") }));

    [Fact]
    public void OnlyTheTdxHostOverHttpsOnItsPortGetsTheSession()
    {
        Assert.True(TdxImageAuthPolicy.SendsCredentials(new("https://tickets.example.edu/TDNext/a.png"), Base));
        Assert.True(TdxImageAuthPolicy.SendsCredentials(new("https://TICKETS.example.edu/a.png"), Base));
        Assert.False(TdxImageAuthPolicy.SendsCredentials(new("http://tickets.example.edu/a.png"), Base));
        Assert.False(TdxImageAuthPolicy.SendsCredentials(new("https://tickets.example.edu:8443/a.png"), Base));
        Assert.False(TdxImageAuthPolicy.SendsCredentials(new("https://tickets.example.edu.evil.example/a.png"), Base));
        Assert.False(TdxImageAuthPolicy.SendsCredentials(new("https://cdn.example.edu/a.png"), Base));
        Assert.False(TdxImageAuthPolicy.SendsCredentials(new("https://tickets.example.edu/a.png"), null));
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("printer.local")]
    [InlineData("intranet")]
    [InlineData("127.0.0.1")]
    [InlineData("127.1")]
    [InlineData("2130706433")]
    [InlineData("0x7f.1")]
    [InlineData("10.1.2.3")]
    [InlineData("192.168.0.9")]
    [InlineData("172.16.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("[::1]")]
    [InlineData("[fe80::1]")]
    [InlineData("[::ffff:10.0.0.1]")]
    public void LocalHostsAreRefused(string host) => Assert.True(TdxImageAuthPolicy.IsLocalHost(host));

    [Theory]
    [InlineData("images.example.edu")]
    [InlineData("93.184.216.34")]
    [InlineData("[2001:db8::1]")]
    public void PublicHostsAreNotLocal(string host) => Assert.False(TdxImageAuthPolicy.IsLocalHost(host));

    [Fact]
    public void ExternalImagesNeedHttpsAndAPublicAnswer()
    {
        var public4 = new Func<string, IReadOnlyList<IPAddress>?>(_ => new[] { IPAddress.Parse("93.184.216.34") });
        var mixed = new Func<string, IReadOnlyList<IPAddress>?>(_ => new[] { IPAddress.Parse("93.184.216.34"), IPAddress.Parse("10.0.0.5") });
        Assert.True(TdxImageAuthPolicy.MayLoadExternal(new("https://images.example.edu/a.png"), public4));
        Assert.False(TdxImageAuthPolicy.MayLoadExternal(new("http://images.example.edu/a.png"), public4));
        Assert.False(TdxImageAuthPolicy.MayLoadExternal(new("https://images.example.edu/a.png"), mixed));
        Assert.False(TdxImageAuthPolicy.MayLoadExternal(new("https://images.example.edu/a.png"), _ => null));
    }

    [Fact]
    public void ExternalSourcesWaitForConsent()
    {
        var image = new TdxBodyImage(
            TdxImageSource.Remote(new("https://tickets.example.edu/TDNext/full.png")),
            TdxImageSource.Remote(new("https://images.example.edu/thumb.png")), "Screenshot");

        Assert.True(image.HasExternalSource(Base));
        Assert.Single(image.LoadableSources(Base, allowExternal: false));
        Assert.Equal(2, image.LoadableSources(Base, allowExternal: true).Count);
    }

    [Fact]
    public async Task ATdxHostImageIsFetchedWithTheToken()
    {
        var stub = new Stub(_ => Image(Png));
        using var loader = Loader(stub);

        var data = await loader.FetchAsync(new("https://tickets.example.edu/TDNext/a.png"));

        Assert.Equal(TdxImageType.Png, data.Type);
        Assert.Equal("Bearer", stub.Requests[0].Headers.Authorization?.Scheme);
        Assert.Equal("token-value", stub.Requests[0].Headers.Authorization?.Parameter);
    }

    [Fact]
    public async Task AnOffHostImageIsFetchedWithoutTheToken()
    {
        var stub = new Stub(_ => Image(Png));
        using var loader = Loader(stub);

        await loader.FetchAsync(new("https://images.example.edu/a.png"));

        Assert.Null(stub.Requests[0].Headers.Authorization);
    }

    [Fact]
    public async Task ARedirectOffTheTdxHostIsNotFollowedWithTheToken()
    {
        var stub = new Stub(request => request.RequestUri!.Host == "tickets.example.edu"
            ? Redirect("https://images.example.edu/a.png") : Image(Png));
        using var loader = Loader(stub);

        await Assert.ThrowsAsync<TdxBodyImageException>(() => loader.FetchAsync(new("https://tickets.example.edu/TDNext/a.png")));

        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task ARedirectWithinTheTdxHostIsFollowedAndKeepsTheToken()
    {
        var stub = new Stub(request => request.RequestUri!.AbsolutePath == "/TDNext/a.png"
            ? Redirect("https://tickets.example.edu/TDNext/b.png") : Image(Png));
        using var loader = Loader(stub);

        await loader.FetchAsync(new("https://tickets.example.edu/TDNext/a.png"));

        Assert.Equal(2, stub.Requests.Count);
        Assert.All(stub.Requests, r => Assert.Equal("token-value", r.Headers.Authorization?.Parameter));
    }

    [Fact]
    public async Task AnOffHostRedirectToALocalAddressIsRefused()
    {
        var stub = new Stub(_ => Redirect("https://127.0.0.1/a.png"));
        using var loader = Loader(stub);

        await Assert.ThrowsAsync<TdxBodyImageException>(() => loader.FetchAsync(new("https://images.example.edu/a.png")));

        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task APlainHttpOrLocalAddressIsNeverRequested()
    {
        var stub = new Stub(_ => Image(Png));
        using var loader = Loader(stub);

        await Assert.ThrowsAsync<TdxBodyImageException>(() => loader.FetchAsync(new("http://images.example.edu/a.png")));
        await Assert.ThrowsAsync<TdxBodyImageException>(() => loader.FetchAsync(new("https://10.0.0.1/a.png")));

        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task APageThatIsNotAnImageIsAnError()
    {
        var stub = new Stub(_ => Image("<html>Sign in</html>"u8.ToArray(), "text/html"));
        using var loader = Loader(stub);

        await Assert.ThrowsAsync<TdxBodyImageException>(() => loader.FetchAsync(new("https://tickets.example.edu/TDNext/a.png")));
    }

    [Fact]
    public async Task ABodyPastTheByteLimitIsAbandoned()
    {
        var stub = new Stub(_ => Image(Png.Concat(new byte[5000]).ToArray()));
        using var loader = Loader(stub);
        loader.ByteLimit = 1000;

        await Assert.ThrowsAsync<TdxBodyImageException>(() => loader.FetchAsync(new("https://images.example.edu/a.png")));
    }

    [Fact]
    public async Task APictureWithTooManyPixelsIsRefused()
    {
        var stub = new Stub(_ => Image(PngOf(20000, 20000)));
        using var loader = Loader(stub);

        await Assert.ThrowsAsync<TdxBodyImageException>(() => loader.FetchAsync(new("https://images.example.edu/a.png")));
    }

    [Fact]
    public async Task AFetchedImageIsKeptForTheNextAsk()
    {
        var stub = new Stub(_ => Image(Png));
        using var loader = Loader(stub);
        var url = new Uri("https://images.example.edu/a.png");

        await loader.FetchAsync(url);
        await loader.FetchAsync(url);

        Assert.Single(stub.Requests);
    }

    [Fact]
    public void ThePixelSizeComesFromTheHeader()
    {
        Assert.Equal((40L, 30L), TdxImageTypes.PixelSize(Png));
        Assert.Equal(TdxImageType.Png, TdxImageTypes.Sniff(Png));
        Assert.Null(TdxImageTypes.Sniff("<html>"u8));
    }

    [Theory]
    [InlineData("https://images.example.edu/shots/screen.png", "screen.png")]
    [InlineData("https://tickets.example.edu/Viewer?fileName=Error%20Dialog.exe", "Error Dialog.png")]
    [InlineData("https://tickets.example.edu/Viewer?fileName=..%2F..%2Fevil", "image.png")]
    [InlineData("https://tickets.example.edu/Viewer?fileName=CON.png", "image.png")]
    public void ASavedNameKeepsAPlainBaseAndTheSniffedExtension(string url, string expected)
    {
        var image = new TdxBodyImage(TdxImageSource.Remote(new(url)), null, null);

        Assert.Equal(expected, image.FileName(Png));
        Assert.Null(image.FileName("<html>"u8));
    }

    private static Task<Stream> Connected(List<IPAddress> seen, IPAddress address)
    {
        seen.Add(address);
        return Task.FromResult<Stream>(new MemoryStream());
    }

    [Fact]
    public async Task AHostThatAnswersPublicThenPrivateNeverConnectsToThePrivateOne()
    {
        var answers = new Queue<IPAddress[]>(new[] { new[] { IPAddress.Parse("93.184.216.34") }, new[] { IPAddress.Parse("10.0.0.5") } });
        Func<string, IReadOnlyList<IPAddress>?> resolve = _ => answers.Dequeue();
        var seen = new List<IPAddress>();

        Assert.True(TdxImageAuthPolicy.MayLoadExternal(new("https://images.example.edu/a.png"), resolve));
        await Assert.ThrowsAsync<HttpRequestException>(() => TdxBodyImageLoader.ConnectCheckedAsync(
            new DnsEndPoint("images.example.edu", 443), resolve, (a, _, _) => Connected(seen, a), default));

        Assert.Empty(seen);
    }

    [Fact]
    public async Task ConnectionTimeGoesToAnAddressThatWasChecked()
    {
        var seen = new List<IPAddress>();

        await TdxBodyImageLoader.ConnectCheckedAsync(new DnsEndPoint("images.example.edu", 443),
            _ => new[] { IPAddress.Parse("93.184.216.34") }, (a, _, _) => Connected(seen, a), default);

        Assert.Equal(new[] { IPAddress.Parse("93.184.216.34") }, seen);
    }

    [Theory]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:10.1.2.3")]
    [InlineData("::1")]
    [InlineData("fd00::1")]
    [InlineData("100.64.0.1")]
    [InlineData("224.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("169.254.1.1")]
    public async Task ALocalAddressIsRefusedAtConnectionTime(string local)
    {
        var seen = new List<IPAddress>();

        await Assert.ThrowsAsync<HttpRequestException>(() => TdxBodyImageLoader.ConnectCheckedAsync(
            new DnsEndPoint("images.example.edu", 443), _ => new[] { IPAddress.Parse(local) }, (a, _, _) => Connected(seen, a), default));

        Assert.Empty(seen);
    }

    [Fact]
    public async Task AMixedAnswerIsRefusedWhole()
    {
        var seen = new List<IPAddress>();

        await Assert.ThrowsAsync<HttpRequestException>(() => TdxBodyImageLoader.ConnectCheckedAsync(
            new DnsEndPoint("images.example.edu", 443),
            _ => new[] { IPAddress.Parse("93.184.216.34"), IPAddress.Parse("192.168.1.9") }, (a, _, _) => Connected(seen, a), default));

        Assert.Empty(seen);
    }

    [Fact]
    public async Task ARedirectToAnIPv4MappedLoopbackIsRefused()
    {
        var stub = new Stub(_ => Redirect("https://[::ffff:127.0.0.1]/a.png"));
        using var loader = Loader(stub);

        await Assert.ThrowsAsync<TdxBodyImageException>(() => loader.FetchAsync(new("https://images.example.edu/a.png")));

        Assert.Single(stub.Requests);
    }
}
