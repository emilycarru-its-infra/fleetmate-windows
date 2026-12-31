using System.Net;
using System.Text;
using System.Text.Json;
using FleetMate.Commands.Devices;
using FleetMate.Commands.Shared;
using FleetMate.Core.Config;
using FleetMate.Core.Models;
using FleetMate.Core.Models.Inventory;
using FleetMate.Core.Providers.Inventory;
using FleetMate.Core.Services;
using FleetMate.Core.Services.Inventory;
using FleetMate.Core.Shared;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// The inventory backend switch reaches the parts that used to call Snipe-IT
/// directly: with Ledgine selected, the asset reads, the
/// field edit, the sign-in and status checks and wipe's inventory targeting
/// go to Ledgine, and nothing is sent to Snipe-IT.
///
/// Every request is answered by a fake: no live inventory is called. Fixtures
/// are hand-authored example values.
/// </summary>
public class LedgineInventoryTests
{
    private const string LocationId = "00000000-0000-0000-0000-0000000000a1";
    private const string OtherLocationId = "00000000-0000-0000-0000-0000000000a2";
    private const string ModelId = "00000000-0000-0000-0000-0000000000b1";

    // MARK: - Fakes

    /// <summary>One request Ledgine was sent.</summary>
    private sealed record Sent(string Method, string Path, IReadOnlyList<KeyValuePair<string, string>> Query,
        string? Body, IReadOnlyDictionary<string, string> Headers)
    {
        public string? Param(string name) => Query.FirstOrDefault(q => q.Key == name).Value;
        public IEnumerable<string> Params(string name) => Query.Where(q => q.Key == name).Select(q => q.Value);
    }

    /// <summary>Stands in for Ledgine's API: records each request and answers from a function. A null answer is a 404.</summary>
    private sealed class FakeLedgine : IInventoryTransport
    {
        private readonly Func<Sent, InventoryApi.Response?> _answer;
        public List<Sent> Requests { get; } = new();

        public FakeLedgine(Func<Sent, InventoryApi.Response?> answer) => _answer = answer;

        public InventoryBackend Backend => InventoryBackend.Ledgine;

        public async Task<InventoryApi.Response> SendAsync(string method, string path,
            IReadOnlyList<KeyValuePair<string, string>>? query = null, HttpContent? content = null,
            IReadOnlyDictionary<string, string>? headers = null, CancellationToken ct = default)
        {
            var sent = new Sent(method, path, query?.ToList() ?? new(),
                content is null ? null : await content.ReadAsStringAsync(ct),
                headers ?? new Dictionary<string, string>());
            Requests.Add(sent);
            return _answer(sent) ?? throw new HttpRequestException("HTTP 404: not found", null, HttpStatusCode.NotFound);
        }
    }

    /// <summary>Counts what reaches the Snipe-IT transport; answers an empty list.</summary>
    private sealed class SnipeRecorder : HttpMessageHandler
    {
        public List<string> Urls { get; } = new();
        private readonly Func<string, string> _body;

        public SnipeRecorder(Func<string, string>? body = null) => _body = body ?? (_ => """{"total":0,"rows":[]}""");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.PathAndQuery;
            Urls.Add(url);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(_body(url), Encoding.UTF8, "application/json"),
            });
        }
    }

    private static InventoryApi.Response Json(string body, string? etag = null, int? total = null) =>
        new(200, Encoding.UTF8.GetBytes(body), "application/json", etag, total);

    private static FleetMateConfig LedgineConfig(string backend = "ledgine") => new()
    {
        InventoryBackend = backend,
        LedgineUrl = "https://ledgine.example.com",
        LedgineOidcAudience = "api://00000000-0000-0000-0000-000000000001",
        SnipeUrl = "https://snipe.example.com",
        SnipeOidcAudience = "api://00000000-0000-0000-0000-000000000002",
    };

    private static FleetMateConfig SnipeConfig() => new()
    {
        SnipeUrl = "https://snipe.example.com",
        SnipeOidcAudience = "api://00000000-0000-0000-0000-000000000002",
    };

    private static LedgineInventoryService Service(FakeLedgine fake) => new(LedgineConfig(), fake);

    private const string Item = """
        {
          "number": 42,
          "name": "LT-0001 Laptop",
          "hostname": "lt-0001",
          "asset_tag": "LT-0001",
          "serial": "SN-0001",
          "notes": "Example item",
          "model": { "name": "Example Book 14", "manufacturer": { "name": "Example Maker" } },
          "class": { "name": "Laptop" },
          "status": { "name": "Deployed", "stage": "in_use" },
          "location": { "name": null, "path": "Main / Room 101" },
          "home_location": { "name": "Store Room" },
          "assignee": { "name": "Example Person", "username": "eperson", "email": "person@example.com", "employee_number": "E-0001" },
          "supplier": { "name": "Example Supplier" },
          "purchase_date": "2025-09-01",
          "warranty_end": "2028-09-01",
          "next_audit_on": "2026-09-01",
          "lease_end": "2029-08-31",
          "created_at": "2025-09-02T10:00:00Z",
          "updated_at": "2026-11-30T12:00:00Z",
          "open_loan": { "checked_out_at": "2025-09-03T09:00:00Z" },
          "purchase_cost": 1299.5,
          "po_number": "PO-0001",
          "usage": "Staff",
          "area": "Example Area",
          "requestable": false,
          "cpu": "Example CPU",
          "memory_gb": 16,
          "storage_gb": 512,
          "colour": "",
          "attributes": { "warranty_tier": "Gold", "loaner": true, "spec": { "nested": 1 } }
        }
        """;

    // MARK: - Status, hand-over and list choices

    private const string Editable = """{ "number": 42, "asset_tag": "LT-0001", "domain_id": "domain-1", "class_id": "class-1", "open_loan": { "id": "loan-1" } }""";
    private static readonly InventoryPerson Another = new("person-2", "Another Example");

    [Fact]
    public async Task StatusesAreTheItemsDomainsAndAChangeCarriesItsVersion()
    {
        var fake = new FakeLedgine(sent => sent.Path == "statuses"
            ? Json("""[{ "id": "s1", "name": "Deployed" }, { "id": "s2", "name": "Storage" }]""")
            : Json(Editable, etag: "W/\"7\""));
        var statuses = await Service(fake).StatusesAsync(42);
        Assert.Equal(new[] { "Deployed", "Storage" }, statuses.Select(s => s.Name));
        Assert.Equal("domain-1", fake.Requests.Last().Param("domain"));
        // Ledgine's rows carry the status name only.
        Assert.Equal("s2", InventoryStatus.Current(statuses, new SnipeStatusLabel { Name = "Storage" })?.Id);

        Assert.Null(await Service(fake).ChangeStatusAsync(42, "s2"));
        var patch = fake.Requests.Last();
        Assert.Equal(("PATCH", "items/42", "W/\"7\""), (patch.Method, patch.Path, patch.Headers["If-Match"]));
        Assert.Equal("""{"status_id":"s2"}""", patch.Body);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HandingADeviceOverChecksItInFirstOnlyWhenItIsOut(bool isOut)
    {
        var fake = new FakeLedgine(_ => Json(isOut ? Editable : """{ "number": 42 }"""));
        Assert.Null(await Service(fake).ReallocateAsync(new SnipeAsset { Id = 42 }, Another, "Handed over"));
        var posts = fake.Requests.Where(r => r.Method == "POST").ToList();
        Assert.Equal(isOut ? new[] { "items/42/checkin", "items/42/checkout" } : new[] { "items/42/checkout" }, posts.Select(p => p.Path));
        Assert.Equal("""{"person_id":"person-2","note":"Handed over"}""", posts.Last().Body);
    }

    [Theory]
    [InlineData("""{"detail": "That item is on loan."}""", "That item is on loan.")]
    [InlineData("""{"detail": [{"loc": ["body"], "msg": "Field required"}, {"msg": "Too long"}]}""", "Field required; Too long")]
    [InlineData("Bad gateway", "HTTP 409: Bad gateway")]
    [InlineData("""{"detail": {}}""", """HTTP 409: {"detail": {}}""")]
    [InlineData("""{"detail": "cut o""", """HTTP 409: {"detail": "cut o""")]
    public void ARefusalIsShownInLedginesOwnWords(string body, string shown)
    {
        var refusal = new HttpRequestException($"HTTP 409: {body}", null, HttpStatusCode.Conflict);
        Assert.Equal(shown, InventoryAssetSources.Describe(refusal, InventoryBackend.Ledgine));
        Assert.Equal(refusal.Message, InventoryAssetSources.Describe(refusal, InventoryBackend.Snipe));
    }

    [Theory]
    [InlineData("2026-01-05T20:30:00Z", "2026-01-05 12:30 PM")]
    [InlineData("2026-01-05T20:30:00.123456+00:00", "2026-01-05 12:30 PM")]
    [InlineData("2026-01-05", "2026-01-05")]
    public void TimesAreShownAsLocalTimes(string raw, string shown)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Vancouver");
        Assert.Equal(shown, LedgineAssetMapping.LocalTime(raw, zone));
    }

    [Fact]
    public async Task AFailedCheckInStopsTheHandOver()
    {
        var fake = new FakeLedgine(sent => sent.Method == "GET" ? Json(Editable) : null);
        Assert.StartsWith("Check-in failed", await Service(fake).ReallocateAsync(new SnipeAsset { Id = 42 }, Another, null));
        Assert.Equal(new[] { "items/42", "items/42/checkin" }, fake.Requests.Select(r => r.Path));
    }

    [Fact]
    public async Task ListChoicesComeFromTheClassAndTheDomain()
    {
        var fake = new FakeLedgine(sent => sent.Path switch
        {
            "classes/class-1" => Json("""{ "fields": [{ "key": "ownership", "type": "select", "options": ["Owned", "Leased"] }, { "key": "imei2", "type": "text" }] }"""),
            "domains/domain-1" => Json("""{ "config": { "item_values": { "usage": ["Assigned", "Shared"], "area": [] } } }"""),
            _ => Json(Editable),
        });
        var options = await Service(fake).FieldOptionsAsync(42);
        Assert.Equal(new[] { "attributes.ownership", "lease_usage", "usage" }, options.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "Assigned", "Shared" }, options["lease_usage"]);
        Assert.All(options.Keys, key => Assert.NotNull(LedgineAssetMapping.PatchBody(key, "x")));
    }

    [Fact]
    public async Task PeopleAreSearchedAmongThoseStillActive()
    {
        var fake = new FakeLedgine(_ => Json("""[{ "id": "p1", "name": "Example Person", "username": "eperson", "department": "Library" }]"""));
        Assert.Equal(new[] { new InventoryPerson("p1", "Example Person", "eperson", "Library") }, await Service(fake).SearchPeopleAsync("example"));
        Assert.Equal(("people", "true"), (fake.Requests.Last().Path, fake.Requests.Last().Param("active")));
    }

    [Fact]
    public void TheHandOffBlockFollowsTheBackend()
    {
        var asset = new SnipeAsset { Id = 42, AssetTag = "LT-0001" };
        var context = AgentContexts.Asset(asset, "https://assets.example.com", InventoryBackend.Ledgine);
        Assert.Contains("https://assets.example.com/lookup?q=42", context.Markdown);
        Assert.Contains("fleetmate inventory assets find-tag --id LT-0001", context.Markdown);
        Assert.DoesNotContain("fleetmate snipe", context.Markdown);
    }

    // MARK: - The backend switch

    [Theory]
    [InlineData(null, InventoryBackend.Snipe)]
    [InlineData("", InventoryBackend.Snipe)]
    [InlineData("snipe", InventoryBackend.Snipe)]
    [InlineData("Snipe-IT", InventoryBackend.Snipe)]
    [InlineData("snipeit", InventoryBackend.Snipe)]
    [InlineData("ledgine", InventoryBackend.Ledgine)]
    [InlineData(" Ledgine ", InventoryBackend.Ledgine)]
    public void BackendNamesParse(string? value, InventoryBackend expected)
    {
        Assert.Equal(expected, InventoryBackends.Parse(value));
        Assert.Equal(expected, InventoryBackends.Configured(new FleetMateConfig { InventoryBackend = value }));
    }

    [Fact]
    public void AnUnknownBackendIsRefusedByNameButSelectsSnipeIt()
    {
        Assert.Null(InventoryBackends.Parse("netbox"));
        var ex = Assert.Throws<InvalidOperationException>(() => InventoryBackends.Configured(new FleetMateConfig { InventoryBackend = "netbox" }));
        Assert.Contains("ledgine", ex.Message);
        // The apps and the CLI keep Snipe-IT, as before the setting existed.
        Assert.True(new FleetMateConfig { InventoryBackend = "netbox", SnipeUrl = "https://snipe.example.com" }.IsSnipeConfigured);
    }

    [Fact]
    public void EachBackendHasADisplayNameAndAKey()
    {
        Assert.Equal("Ledgine", InventoryBackend.Ledgine.DisplayName());
        Assert.Equal("ledgine", InventoryBackend.Ledgine.Key());
        Assert.Equal("Snipe-IT", InventoryBackend.Snipe.DisplayName());
    }

    [Fact]
    public void SnipeItIsTheDefaultAndStaysConfiguredAsBefore()
    {
        var config = SnipeConfig();
        Assert.True(config.UsesSnipeInventory);
        Assert.True(config.IsSnipeConfigured);
        Assert.True(config.IsInventoryConfigured);
        Assert.Null(SnipeService.NotSelectedMessage(config));
        using var snipe = SnipeService.FromConfig(config);
        Assert.Equal("https://snipe.example.com", snipe.BaseUrl);
    }

    [Fact]
    public void WithLedgineSelectedSnipeItIsNotConfigured()
    {
        var config = LedgineConfig();
        Assert.False(config.UsesSnipeInventory);
        Assert.False(config.IsSnipeConfigured);
        Assert.True(config.IsLedgineConfigured);
        Assert.True(config.IsInventoryConfigured);
        using var snipe = SnipeService.FromConfig(config);
        Assert.False(snipe.IsConfigured);
        Assert.Equal(
            "The Snipe-IT backend is not selected: inventory_backend is Ledgine. Use fleetmate inventory, which follows that setting.",
            SnipeService.NotSelectedMessage(config));
    }

    [Fact]
    public void LedgineNeedsAnAddressAndAnAudienceOrKey()
    {
        Assert.False(new FleetMateConfig { InventoryBackend = "ledgine", LedgineUrl = "https://ledgine.example.com" }.IsLedgineConfigured);
        Assert.False(new FleetMateConfig { InventoryBackend = "ledgine", LedgineOidcAudience = "api://x" }.IsLedgineConfigured);
        Assert.True(new FleetMateConfig { InventoryBackend = "ledgine", LedgineUrl = "https://ledgine.example.com", LedgineApiKey = "example" }.IsLedgineConfigured);
    }

    // MARK: - No Snipe-IT request with Ledgine selected

    [Fact]
    public async Task ASnipeServiceWithNoAddressRefusesEveryCallBeforeSending()
    {
        var recorder = new SnipeRecorder();
        // An audience, so the credential check passes and the request is attempted.
        using var snipe = new SnipeService(baseUrl: null, apiKey: null, cacheMinutes: 5,
            oidcAudience: "api://00000000-0000-0000-0000-000000000002", transport: recorder);

        var ex = await Assert.ThrowsAsync<SnipeException>(() => snipe.GetAssetsAsync());
        Assert.Equal(SnipeService.NotSelectedReason, ex.Message);
        Assert.Null(await snipe.GetAssetAsync(7));
        Assert.Empty(await snipe.GetActivityAsync());
        Assert.Null(await snipe.PatchAssetFieldAsync(7, "notes", "x"));
        Assert.Contains(SnipeService.NotSelectedReason, snipe.LastError);
        Assert.Empty(recorder.Urls);
    }

    [Fact]
    public void TheFactoriesHandBackLedgineWhenItIsSelected()
    {
        var config = LedgineConfig();
        var fake = new FakeLedgine(_ => Json("[]"));
        var source = InventoryAssetSources.Create(config, ledgineTransport: fake);
        Assert.IsType<LedgineInventoryService>(source);
        Assert.Equal(InventoryBackend.Ledgine, source.Backend);
        Assert.Equal(InventoryCapabilities.Ledgine, source.Capabilities);
        Assert.Null(source.WebUrl(42));
        Assert.Null(source.WebBaseUrl);
        config.LedgineWebUrl = "https://assets.example.com/";
        Assert.Equal("https://assets.example.com/lookup?q=42", InventoryAssetSources.Create(config, ledgineTransport: fake).WebUrl(42));
        Assert.IsType<LedgineAssetProvider>(InventoryAssetProviders.Create(config, fake));
    }

    [Fact]
    public void TheFactoriesHandBackSnipeItByDefault()
    {
        var config = SnipeConfig();
        using var snipe = SnipeService.FromConfig(config);
        var source = Assert.IsType<SnipeAssetSource>(InventoryAssetSources.Create(config, snipe));
        Assert.Same(snipe, source.Snipe);
        Assert.Equal(InventoryCapabilities.Snipe, source.Capabilities);
        Assert.Equal("https://snipe.example.com/hardware/7", source.WebUrl(7));
        Assert.IsType<SnipeAssetProvider>(InventoryAssetProviders.Create(config));
    }

    [Fact]
    public async Task TheLedgineSourceNeverReachesSnipeIt()
    {
        var fake = new FakeLedgine(sent => sent.Path switch
        {
            "items" => Json($"[{Item}]"),
            "items/lookup" => null,
            _ => Json("[]"),
        });
        var source = InventoryAssetSources.Create(LedgineConfig(), ledgineTransport: fake);
        await source.FetchAllAssetsAsync();
        await source.FetchAssetBySerialAsync("SN-0001");
        await source.FetchActivityAsync(10);
        // Every request went to the Ledgine transport, none to a Snipe-IT path.
        Assert.All(fake.Requests, r => Assert.DoesNotContain("hardware", r.Path));
        Assert.Equal(3, fake.Requests.Count);
    }

    // MARK: - Mapping

    [Fact]
    public void AnItemMapsIntoTheSnipeItShapeWithItsNumberAsTheId()
    {
        using var doc = JsonDocument.Parse(Item);
        var asset = LedgineAssetMapping.Asset(doc.RootElement)!;

        Assert.Equal(42, asset.Id);
        Assert.Equal("LT-0001 Laptop", asset.Name);
        Assert.Equal("LT-0001", asset.AssetTag);
        Assert.Equal("SN-0001", asset.Serial);
        Assert.Equal("Example Book 14", asset.Model?.Name);
        Assert.Equal("Example Maker", asset.Manufacturer?.Name);
        Assert.Equal("Laptop", asset.Category?.Name);
        Assert.Equal("Deployed", asset.StatusLabel?.Name);
        Assert.Equal("deployed", asset.StatusLabel?.StatusMeta);
        Assert.Equal("Main / Room 101", asset.Location?.Name);
        Assert.Equal("Store Room", asset.RtdLocation?.Name);
        Assert.Equal("Example Person", asset.AssignedTo?.Name);
        Assert.Equal("user", asset.AssignedTo?.Type);
        Assert.Equal("person@example.com", asset.AssignedTo?.Email);
        Assert.Equal("E-0001", asset.AssignedTo?.EmployeeNumber);
        Assert.Equal("Example Supplier", asset.Supplier?.Name);
        Assert.Equal("2025-09-01", asset.PurchaseDate?.Date);
        Assert.Equal("2028-09-01", asset.WarrantyExpires?.Date);
        Assert.Equal("2026-09-01", asset.NextAuditDate?.DateTime);
        Assert.Equal("2029-08-31", asset.LeaseEndDate?.Date);
        Assert.Equal("2026-11-30T12:00:00Z", asset.UpdatedAt?.DateTime);
        Assert.Equal("2025-09-03T09:00:00Z", asset.LastCheckout?.DateTime);
        Assert.Equal("1299.5", asset.PurchaseCost);
        Assert.Equal("PO-0001", asset.PoNumber);
        Assert.Equal("Staff", asset.Usage);
        Assert.Equal("Example Area", asset.Area);
        Assert.False(asset.Requestable);

        // Columns become custom fields whose Field is what a PATCH writes.
        var memory = asset.CustomFields!["Memory (GB)"];
        Assert.Equal(("memory_gb", "16", "specs"), (memory.Field, memory.Value, memory.FieldGroup));
        Assert.Equal("Example CPU", asset.CustomFieldByName("CPU"));
        Assert.Equal("lt-0001", asset.CustomFields["Hostname"].Value);
        Assert.False(asset.CustomFields.ContainsKey("Colour")); // blank: not shown
        // Attributes become custom fields named for their key; objects are left out.
        Assert.Equal("attributes.warranty_tier", asset.CustomFields["Warranty Tier"].Field);
        Assert.Equal("Gold", asset.CustomFields["Warranty Tier"].Value);
        Assert.Equal("Yes", asset.CustomFields["Loaner"].Value);
        Assert.False(asset.CustomFields.ContainsKey("Spec"));
    }

    [Theory]
    [InlineData("""{"person":{"name":"Example Person"}}""", "Example Person", "user", "deployed")]
    [InlineData("""{"person":null,"location":{"name":"Room 101"}}""", "Room 101", "location", "deployed")]
    [InlineData("""{"location":null,"target_item":{"asset_tag":"EXAMPLE-002"}}""", "EXAMPLE-002", "asset", "deployed")]
    [InlineData("null", null, null, "deployable")]
    public void AnythingCheckedOutIsDeployedAsInSnipeIt(string loan, string? name, string? type, string meta)
    {
        using var doc = JsonDocument.Parse(
            $$"""{"number":4,"assignee":null,"status":{"name":"Active","stage":"in_stock"},"open_loan":{{loan}}}""");
        var asset = LedgineAssetMapping.Asset(doc.RootElement)!;
        Assert.Equal((name, type), (asset.AssignedTo?.Name, asset.AssignedTo?.Type));
        Assert.Equal(("Active", meta), (asset.StatusLabel?.Name, asset.StatusLabel?.StatusMeta));
    }

    [Fact]
    public void AnItemWithoutANumberIsSkipped()
    {
        using var doc = JsonDocument.Parse("""[{"name":"no number"},{"number":"7","asset_tag":"LT-0007"}]""");
        var assets = LedgineAssetMapping.Assets(doc.RootElement);
        Assert.Equal(7, Assert.Single(assets).Id);
    }

    [Theory]
    [InlineData("in_stock", "deployable")]
    [InlineData("in_use", "deployed")]
    [InlineData("ordered", "pending")]
    [InlineData("in_repair", "undeployable")]
    [InlineData("retired", "archived")]
    [InlineData("disposed", "archived")]
    [InlineData("lost", "archived")]
    [InlineData("unheard_of", null)]
    public void StagesMapToSnipeItStatusMeta(string stage, string? meta) =>
        Assert.Equal(meta, LedgineAssetMapping.StatusMeta(stage));

    [Fact]
    public void AnEventMapsIntoAHistoryRowAndAnActivityRow()
    {
        using var doc = JsonDocument.Parse("""
            {
              "id": 9001,
              "type": "item.status_changed",
              "occurred_at": "2026-12-01T10:00:00Z",
              "actor": { "name": "Example Person" },
              "data": { "status": ["In Stock", "Deployed"], "memory_gb": [8, 16], "note": "moved" },
              "subject_type": "item",
              "subject_name": "LT-0001 Laptop",
              "item": { "number": 42, "name": "LT-0001 Laptop", "asset_tag": "LT-0001" },
              "target": { "kind": "person", "name": "Another Person" }
            }
            """);
        var row = LedgineAssetMapping.Activity(doc.RootElement)!;

        Assert.Equal(9001, row.Id);
        Assert.Equal("status changed", row.ActionType);
        Assert.Equal("Example Person", row.Admin?.Name);
        Assert.Equal("Example Person", row.CreatedBy?.Name);
        Assert.Equal("Another Person", row.Target?.Name);
        Assert.Equal("user", row.Target?.Type);
        Assert.Equal("2026-12-01T10:00:00Z", row.CreatedAt?.DateTime);
        Assert.Equal((42, "LT-0001 Laptop", "asset"), (row.Item!.Id, row.Item.Name, row.Item.Type));

        var entry = SnipeHistory.ToEntry(row);
        Assert.Equal("status changed", entry.Action);
        Assert.Equal("Example Person", entry.By);
        Assert.Contains(entry.Changes, c => c is { Field: "Status", Old: "In Stock", New: "Deployed" });
        Assert.Contains(entry.Changes, c => c is { Old: "8", New: "16" });
        Assert.Contains(entry.Changes, c => c is { Field: "Note", Old: null, New: "moved" });
    }

    [Theory]
    [InlineData("""{"id":1,"type":"item.created","actor_kind":"system"}""", "Ledgine", "created")]
    [InlineData("""{"id":2,"type":"item.updated","actor_kind":"api_key"}""", "API key", "updated")]
    public void AnEventWithoutAPersonNamesWhoActed(string json, string actor, string action)
    {
        using var doc = JsonDocument.Parse(json);
        var row = LedgineAssetMapping.Activity(doc.RootElement)!;
        Assert.Equal(actor, row.Admin?.Name);
        Assert.Equal(action, row.ActionType);
        Assert.Null(row.LogMeta);
    }

    [Fact]
    public void AnEventWithoutAnIdIsSkipped()
    {
        using var doc = JsonDocument.Parse("""[{"type":"item.created"},{"id":3,"type":"item.created"}]""");
        Assert.Equal(3, Assert.Single(LedgineAssetMapping.Activities(doc.RootElement)).Id);
    }

    // MARK: - Patch body

    [Theory]
    [InlineData("memory_gb", "32", """{"memory_gb":32}""")]
    [InlineData("memory_gb", " ", """{"memory_gb":null}""")]
    [InlineData("cpu", " Example CPU ", """{"cpu":"Example CPU"}""")]
    [InlineData("notes", "", """{"notes":null}""")]
    [InlineData("lease_usage", "Lab", """{"usage":"Lab"}""")]
    [InlineData("lease_area", "North", """{"area":"North"}""")]
    [InlineData("attributes.warranty_tier", "Silver", """{"attributes":{"warranty_tier":"Silver"}}""")]
    [InlineData("attributes.warranty_tier", "", """{"attributes":{"warranty_tier":null}}""")]
    [InlineData("asset_tag", "LT-0002", """{"asset_tag":"LT-0002"}""")]
    public void AFieldEditBecomesTheBodyLedgineTakes(string field, string value, string expected) =>
        Assert.Equal(expected, LedgineAssetMapping.PatchBody(field, value)!.ToJsonString());

    [Theory]
    [InlineData("memory_gb", "lots")]
    [InlineData("asset_tag", "")]
    [InlineData("ownership_type", "Leased")]
    [InlineData("_snipeit_platform_11", "Mac")]
    [InlineData("attributes.", "x")]
    public void AFieldLedgineCannotTakeFromHereHasNoBody(string field, string value) =>
        Assert.Null(LedgineAssetMapping.PatchBody(field, value));

    // MARK: - Ledgine requests

    [Fact]
    public async Task AllAssetsArePagedFiveHundredAtATime()
    {
        var full = "[" + string.Join(",", Enumerable.Range(1, 500).Select(n => $$"""{"number":{{n}}}""")) + "]";
        var fake = new FakeLedgine(sent => sent.Param("offset") == "0" ? Json(full) : Json("""[{"number":501}]"""));

        var assets = await Service(fake).FetchAllAssetsAsync();

        Assert.Equal(501, assets.Count);
        Assert.Equal(new[] { "0", "500" }, fake.Requests.Select(r => r.Param("offset")));
        Assert.All(fake.Requests, r => Assert.Equal(("GET", "items", "500"), (r.Method, r.Path, r.Param("limit"))));
    }

    [Fact]
    public async Task TheInventoryTabAsksLedgineForItsClassesOnly()
    {
        var full = "[" + string.Join(",", Enumerable.Range(1, 500).Select(n => $$"""{"number":{{n}}}""")) + "]";
        var fake = new FakeLedgine(sent => sent.Path == "classes"
            ? Json("""
                [{"id":"c-laptop","name":"Laptop"},{"id":"c-port","name":"Network port"},{"id":"c-display","name":"Display"},
                 {"id":"c-tablet","name":"Graphics Tablet"},{"id":"c-lower","name":"desktop"},{"id":"c-desktop","name":"Desktop"},
                 {"id":"c-laptop-2","name":"Laptop"}]
                """)
            : sent.Param("offset") == "0" ? Json(full) : Json("""[{"number":501}]"""));

        Assert.Equal(501, (await Service(fake).FetchInventoryAssetsAsync()).Count);

        Assert.Equal(new[] { "classes", "items", "items" }, fake.Requests.Select(r => r.Path));
        Assert.All(fake.Requests.Skip(1), r => Assert.Equal(
            new[] { "c-laptop", "c-display", "c-desktop", "c-laptop-2" },
            r.Query!.Where(p => p.Key == "class").Select(p => p.Value)));
    }

    [Fact]
    public async Task TheInventoryTabNeverFallsBackToEveryAsset()
    {
        var fake = new FakeLedgine(_ => Json("""[{"id":"c-port","name":"Network port"}]"""));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(fake).FetchInventoryAssetsAsync());
        Assert.Equal("classes", Assert.Single(fake.Requests).Path);
    }

    [Fact]
    public async Task PagingStopsAtTheReportedTotal()
    {
        var full = "[" + string.Join(",", Enumerable.Range(1, 500).Select(n => $$"""{"number":{{n}}}""")) + "]";
        var fake = new FakeLedgine(_ => Json(full, total: 500));
        Assert.Equal(500, (await Service(fake).FetchAllAssetsAsync()).Count);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task LookupsSearchesHistoryAndActivityUseLedginesPaths()
    {
        var fake = new FakeLedgine(sent => sent.Path switch
        {
            "items/lookup" when sent.Param("tag") == "LT-0001" => Json(Item),
            "items/lookup" => null,
            "items/42" => Json(Item),
            "items/9" => null,
            _ => Json("[]"),
        });
        var service = Service(fake);

        Assert.Equal(42, (await service.FetchAssetByTagAsync("LT-0001"))?.Id);
        Assert.Null(await service.FetchAssetBySerialAsync("SN-9999"));
        Assert.Equal(42, (await service.FetchAssetAsync(42))?.Id);
        Assert.Null(await service.FetchAssetAsync(9));
        await service.SearchAssetsAsync("laptop", 2000);
        await service.FetchHistoryAsync(42);
        await service.FetchActivityAsync(50);

        Assert.Equal("SN-9999", fake.Requests[1].Param("serial"));
        var search = fake.Requests[4];
        Assert.Equal(("items", "laptop", "500"), (search.Path, search.Param("q"), search.Param("limit")));
        Assert.Equal("items/42/events", fake.Requests[5].Path);
        var activity = fake.Requests[6];
        Assert.Equal(("events", "item", "50"), (activity.Path, activity.Param("subject_type"), activity.Param("limit")));
        Assert.All(fake.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Fact]
    public async Task AFieldEditSendsTheItemsEntityTagAsIfMatch()
    {
        var fake = new FakeLedgine(sent => sent.Method == "GET" ? Json(Item, etag: "\"v7\"") : Json(Item, etag: "\"v8\""));

        Assert.Null(await Service(fake).UpdateFieldAsync(42, "cpu", "Example CPU 2"));

        Assert.Equal(2, fake.Requests.Count);
        Assert.Equal(("GET", "items/42"), (fake.Requests[0].Method, fake.Requests[0].Path));
        var patch = fake.Requests[1];
        Assert.Equal(("PATCH", "items/42"), (patch.Method, patch.Path));
        Assert.Equal("\"v7\"", patch.Headers["If-Match"]);
        Assert.Equal("""{"cpu":"Example CPU 2"}""", patch.Body);
    }

    [Fact]
    public async Task AFieldEditWithoutAnEntityTagIsNotSent()
    {
        var fake = new FakeLedgine(_ => Json(Item));
        Assert.Contains("version", await Service(fake).UpdateFieldAsync(42, "cpu", "x"));
        Assert.DoesNotContain(fake.Requests, r => r.Method == "PATCH");
    }

    [Fact]
    public async Task AFieldLedgineCannotTakeIsRefusedWithoutARequest()
    {
        var fake = new FakeLedgine(_ => Json(Item, etag: "\"v1\""));
        Assert.Contains("cannot be edited", await Service(fake).UpdateFieldAsync(42, "ownership_type", "Leased"));
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task TheSignedInPersonComesFromMe()
    {
        var fake = new FakeLedgine(sent => sent.Path == "me"
            ? Json("""{"person":{"name":"Example Person","email":"person@example.com"}}""")
            : null);
        Assert.Equal("Example Person", await Service(fake).SignedInPersonAsync());
    }

    [Fact]
    public async Task StatusCountsUseTheTotalHeaderPerStage()
    {
        var fake = new FakeLedgine(sent =>
        {
            var stages = sent.Params("stage").ToList();
            var total = sent.Path == "locations" ? 4
                : stages.Count == 0 ? 120
                : stages.SequenceEqual(new[] { "in_use" }) ? 80
                : stages.SequenceEqual(new[] { "in_stock" }) ? 30
                : stages.SequenceEqual(new[] { "retired", "disposed", "lost" }) ? 10
                : -1;
            return Json("[]", total: total);
        });

        var status = await LedgineStatus.CheckAsync(LedgineConfig(), fake);

        Assert.Null(status.Error);
        Assert.Equal((120, 80, 30, 10, 4), (status.TotalAssets, status.Deployed, status.Ready, status.Archived, status.Locations));
        Assert.All(fake.Requests, r => Assert.Equal("1", r.Param("limit")));
    }

    [Fact]
    public async Task AStatusFailureIsReportedNotThrown()
    {
        var fake = new FakeLedgine(_ => throw new HttpRequestException("HTTP 401: denied", null, HttpStatusCode.Unauthorized));
        var status = await LedgineStatus.CheckAsync(LedgineConfig(), fake);
        Assert.Contains("401", status.Error);
    }

    [Fact]
    public async Task WithoutAnAudienceTheServiceSaysWhatToSet()
    {
        var service = new LedgineInventoryService(new FleetMateConfig { InventoryBackend = "ledgine", LedgineUrl = "https://ledgine.example.com" });
        Assert.False(service.IsConfigured);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.FetchAllAssetsAsync());
        Assert.Contains("ledgine_oidc_audience", ex.Message);
    }

    // MARK: - Wipe targeting

    private const string ChildLocationId = "00000000-0000-0000-0000-0000000000a3";
    private const string OtherModelId = "00000000-0000-0000-0000-0000000000b2";

    private static string Loc(string id, string name, string path) =>
        $$"""{"id":"{{id}}","name":"{{name}}","path":"{{path}}"}""";

    private static string ItemAt(int number, string? serial, string locationId, string? stage = "in_use", string? group = null)
    {
        var serialJson = serial == null ? "null" : JsonSerializer.Serialize(serial);
        var status = stage == null ? "{}" : "{\"stage\":\"" + stage + "\"" + (group == null ? "" : ",\"group\":\"" + group + "\"") + "}";
        return "{\"number\":" + number + ",\"serial\":" + serialJson
            + ",\"location\":{\"id\":\"" + locationId + "\",\"path\":\"Main / Room 101\"},\"status\":" + status + "}";
    }

    private static string ModelRow(string id, string name, string? maker) =>
        "{\"id\":\"" + id + "\",\"name\":" + JsonSerializer.Serialize(name)
        + ",\"manufacturer\":" + (maker == null ? "null" : "{\"name\":" + JsonSerializer.Serialize(maker) + "}") + "}";

    private static string Rows(IEnumerable<string> rows) => "[" + string.Join(",", rows) + "]";

    private static FakeLedgine WipeLedgine(string? locations = null, string? models = null, string? items = null) => new(sent => sent.Path switch
    {
        "locations" => Json(locations ?? Rows(new[]
        {
            Loc(OtherLocationId, "Room 101 Annex", "Main / Room 101 Annex"),
            Loc(LocationId, "room 101", "Main / Room 101"),
            Loc(ChildLocationId, "Room 101 Cupboard", "Main / Room 101 / Room 101 Cupboard"),
        })),
        "models" => Json(models ?? "[]"),
        "items" => Json(items ?? Rows(new[]
        {
            ItemAt(1, "SN-0001", LocationId),
            ItemAt(2, " ", LocationId),
            ItemAt(3, "SN-0003", LocationId, "in_stock"),
        })),
        _ => null,
    });

    [Fact]
    public async Task WipeTargetsTheOneLedgineLocationWhoseNameMatchesExactly()
    {
        var fake = WipeLedgine();
        var lookup = await Service(fake).TargetSerialsAsync(" Room 101 ", null);

        var found = Assert.IsType<InventoryTargetLookup.Serials>(lookup);
        Assert.Equal(new[] { "SN-0001", "SN-0003" }, found.Values);
        Assert.Equal(1, found.SkippedWithoutSerial);
        Assert.Equal("Main / Room 101", found.LocationPath);
        var search = fake.Requests[0];
        Assert.Equal(("locations", "Room 101", "500", "0"), (search.Path, search.Param("q"), search.Param("limit"), search.Param("offset")));
        Assert.Equal(LocationId, fake.Requests[1].Param("location"));
    }

    [Fact]
    public async Task WipeMatchesALedgineLocationByItsFullPath()
    {
        var lookup = await Service(WipeLedgine()).TargetSerialsAsync("main / room 101", null);
        Assert.Equal("Main / Room 101", Assert.IsType<InventoryTargetLookup.Serials>(lookup).LocationPath);
    }

    [Fact]
    public async Task TwoExactLedgineLocationsAreAmbiguousAndNoItemsAreRead()
    {
        var fake = WipeLedgine(locations: Rows(new[]
        {
            Loc(LocationId, "Room 101", "Main / Room 101"),
            Loc(OtherLocationId, "Room 101", "North / Room 101"),
            Loc(ChildLocationId, "Room 1010", "Main / Room 1010"),
        }));

        var lookup = await Service(fake).TargetSerialsAsync("Room 101", null);

        Assert.Equal(new[] { "Main / Room 101", "North / Room 101" },
            Assert.IsType<InventoryTargetLookup.AmbiguousLocation>(lookup).Candidates);
        Assert.DoesNotContain(fake.Requests, r => r.Path == "items");
    }

    [Fact]
    public async Task NoExactLedgineLocationListsAtMostTenNearMissesAndReadsNoItems()
    {
        var fake = WipeLedgine(locations: Rows(Enumerable.Range(1, 12)
            .Select(n => Loc($"00000000-0000-0000-0000-{n:000000000000}", $"Room 101-{n}", $"Main / Room 101-{n}"))));

        var lookup = await Service(fake).TargetSerialsAsync("Room 101", null);

        var none = Assert.IsType<InventoryTargetLookup.NoLocation>(lookup);
        Assert.Equal(10, none.Candidates.Count);
        Assert.Equal("Main / Room 101-1", none.Candidates[0]);
        Assert.DoesNotContain(fake.Requests, r => r.Path == "items");
    }

    [Fact]
    public async Task AnExactLedgineLocationOnTheSecondPageIsFound()
    {
        var near = Rows(Enumerable.Range(1, 500).Select(n => Loc(OtherLocationId, $"Room 101-{n}", $"Main / Room 101-{n}")));
        var fake = new FakeLedgine(sent => sent.Path switch
        {
            "locations" when sent.Param("offset") == "0" => Json(near, total: 501),
            "locations" => Json(Rows(new[] { Loc(LocationId, "Room 101", "Main / Room 101") }), total: 501),
            "items" => Json(Rows(new[] { ItemAt(1, "SN-0001", LocationId) })),
            _ => null,
        });

        var lookup = await Service(fake).TargetSerialsAsync("Room 101", null);

        Assert.Equal(new[] { "SN-0001" }, Assert.IsType<InventoryTargetLookup.Serials>(lookup).Values);
        Assert.Equal(new[] { "0", "500" }, fake.Requests.Where(r => r.Path == "locations").Select(r => r.Param("offset")));
    }

    [Fact]
    public async Task ALedgineModelMatchesOnItsNameNotItsManufacturer()
    {
        var models = Rows(new[]
        {
            ModelRow(OtherModelId, "Book 14", "Example"),
            ModelRow(ModelId, "Example", "Other Maker"),
        });
        var fake = WipeLedgine(models: models);

        var found = Assert.IsType<InventoryTargetLookup.Serials>(await Service(fake).TargetSerialsAsync(null, "example"));
        Assert.Equal("Example", found.ModelName);
        Assert.Equal(ModelId, fake.Requests.Single(r => r.Path == "items").Param("model"));

        // Only the manufacturer matches: no model is chosen.
        var makerOnly = WipeLedgine(models: Rows(new[] { ModelRow(OtherModelId, "Book 14", "Example") }));
        var none = Assert.IsType<InventoryTargetLookup.NoModel>(await Service(makerOnly).TargetSerialsAsync(null, "Example"));
        Assert.Equal(new[] { "Book 14 (Example)" }, none.Candidates);
        Assert.DoesNotContain(makerOnly.Requests, r => r.Path == "items");
    }

    [Fact]
    public async Task TwoExactLedgineModelsAreAmbiguous()
    {
        var fake = WipeLedgine(models: Rows(new[]
        {
            ModelRow(ModelId, "Book 14", "Example"),
            ModelRow(OtherModelId, "Book 14", null),
        }));
        var many = Assert.IsType<InventoryTargetLookup.AmbiguousModel>(await Service(fake).TargetSerialsAsync(null, "Book 14"));
        Assert.Equal(new[] { "Book 14 (Example)", "Book 14" }, many.Candidates);
    }

    [Fact]
    public async Task ItemsInChildLocationsAreLeftOutAndCounted()
    {
        var fake = WipeLedgine(items: Rows(new[]
        {
            ItemAt(1, "SN-0001", LocationId),
            ItemAt(2, "SN-0002", ChildLocationId),
            ItemAt(3, "SN-0003", ChildLocationId),
        }));
        var found = Assert.IsType<InventoryTargetLookup.Serials>(await Service(fake).TargetSerialsAsync("Room 101", null));
        Assert.Equal(new[] { "SN-0001" }, found.Values);
        Assert.Equal(2, found.LeftOutChildLocations);
    }

    [Fact]
    public async Task RetiredDisposedLostAndStagelessItemsAreLeftOutAndCounted()
    {
        var fake = WipeLedgine(items: Rows(new[]
        {
            ItemAt(1, "SN-0001", LocationId, "in_use"),
            ItemAt(2, "SN-0002", LocationId, "retired"),
            ItemAt(3, "SN-0003", LocationId, "disposed"),
            ItemAt(4, "SN-0004", LocationId, "lost"),
            ItemAt(5, "SN-0005", LocationId, null),
            ItemAt(6, "SN-0006", LocationId, "in_repair"),
        }));
        var found = Assert.IsType<InventoryTargetLookup.Serials>(await Service(fake).TargetSerialsAsync("Room 101", null));
        Assert.Equal(new[] { "SN-0001", "SN-0006" }, found.Values);
        Assert.Equal(4, found.LeftOutRetired);
        Assert.Equal(0, found.LeftOutChildLocations);
    }

    [Fact]
    public async Task StoredItemsAndStagesItDoesNotKnowAreLeftOutAndCounted()
    {
        var fake = WipeLedgine(items: Rows(new[]
        {
            ItemAt(1, "SN-0001", LocationId, "in_stock", "Active"),
            ItemAt(2, "SN-0002", LocationId, "in_stock", "Storage"),
            ItemAt(3, "SN-0003", LocationId, "in_stock", "Archived"),
            ItemAt(4, "SN-0004", LocationId, "in_stock", "storage"),
            ItemAt(5, "SN-0005", LocationId, "a_later_stage", "Active"),
        }));
        var found = Assert.IsType<InventoryTargetLookup.Serials>(await Service(fake).TargetSerialsAsync("Room 101", null));
        Assert.Equal(new[] { "SN-0001" }, found.Values);
        Assert.Equal(4, found.LeftOutRetired);
    }

    [Fact]
    public async Task AnErrorOnTheSecondItemsPageThrowsRatherThanReturningPart()
    {
        var page = Rows(Enumerable.Range(1, 500).Select(n => ItemAt(n, $"SN-{n:0000}", LocationId)));
        var fake = new FakeLedgine(sent => sent.Path == "items" && sent.Param("offset") != "0"
            ? throw new HttpRequestException("HTTP 500: error", null, HttpStatusCode.InternalServerError)
            : Json(page));
        await Assert.ThrowsAsync<HttpRequestException>(() => Service(fake).TargetSerialsAsync(LocationId, null));
    }

    [Fact]
    public async Task AnErrorOnTheSecondLocationsPageThrows()
    {
        var page = Rows(Enumerable.Range(1, 500).Select(n => Loc(OtherLocationId, $"Room 101-{n}", $"Main / Room 101-{n}")));
        var fake = new FakeLedgine(sent => sent.Path == "locations" && sent.Param("offset") != "0"
            ? throw new HttpRequestException("HTTP 500: error", null, HttpStatusCode.InternalServerError)
            : Json(page));
        await Assert.ThrowsAsync<HttpRequestException>(() => Service(fake).TargetSerialsAsync("Room 101", null));
        Assert.DoesNotContain(fake.Requests, r => r.Path == "items");
    }

    [Fact]
    public async Task ALedgineUuidIsReadDirectlyWithNoSearch()
    {
        var fake = new FakeLedgine(sent => sent.Path switch
        {
            $"locations/{LocationId}" => Json(Loc(LocationId, "Room 101", "Main / Room 101")),
            $"models/{ModelId}" => Json(ModelRow(ModelId, "Book 14", "Example")),
            "items" => Json(Rows(new[] { ItemAt(1, "SN-0001", LocationId) })),
            _ => null,
        });

        var found = Assert.IsType<InventoryTargetLookup.Serials>(await Service(fake).TargetSerialsAsync(LocationId, ModelId));

        Assert.Equal(new[] { "SN-0001" }, found.Values);
        Assert.Equal(("Main / Room 101", "Book 14"), (found.LocationPath, found.ModelName));
        Assert.DoesNotContain(fake.Requests, r => r.Path is "locations" or "models");
        var items = fake.Requests.Single(r => r.Path == "items");
        Assert.Equal((LocationId, ModelId), (items.Param("location"), items.Param("model")));
    }

    [Fact]
    public async Task ALedgineUuidThatIsNotThereMatchesNothing()
    {
        var fake = new FakeLedgine(sent => sent.Path == $"locations/{LocationId}" ? Json(Loc(LocationId, "Room 101", "Main / Room 101")) : null);

        var noLocation = Assert.IsType<InventoryTargetLookup.NoLocation>(await Service(fake).TargetSerialsAsync(OtherLocationId, null));
        Assert.Empty(noLocation.Candidates);
        var noModel = Assert.IsType<InventoryTargetLookup.NoModel>(await Service(fake).TargetSerialsAsync(LocationId, ModelId));
        Assert.Empty(noModel.Candidates);
        Assert.DoesNotContain(fake.Requests, r => r.Path == "items");

        var failing = new FakeLedgine(_ => throw new HttpRequestException("HTTP 500: error", null, HttpStatusCode.InternalServerError));
        await Assert.ThrowsAsync<HttpRequestException>(() => Service(failing).TargetSerialsAsync(LocationId, null));
    }

    [Fact]
    public async Task WipeAddsTheLedgineSerialsToTheOnesGiven()
    {
        var targets = await WipeCommand.ResolveTargetsAsync(new[] { "SN-0009", "SN-0001" }, "Room 101", null, null, Service(WipeLedgine()));
        Assert.Equal(new[] { "SN-0009", "SN-0001", "SN-0003" }, targets);
    }

    [Fact]
    public async Task WipeStopsOnALedgineMissEvenWithSerialsGiven()
    {
        var none = new FakeLedgine(_ => Json("[]"));
        Assert.Null(await WipeCommand.ResolveTargetsAsync(new[] { "SN-0009" }, "Nowhere", null, null, Service(none)));

        var ambiguous = WipeLedgine(locations: Rows(new[]
        {
            Loc(LocationId, "Room 101", "Main / Room 101"),
            Loc(OtherLocationId, "Room 101", "North / Room 101"),
        }));
        Assert.Null(await WipeCommand.ResolveTargetsAsync(new[] { "SN-0009" }, "Room 101", null, null, Service(ambiguous)));

        var failing = new FakeLedgine(_ => throw new HttpRequestException("HTTP 500: error", null, HttpStatusCode.InternalServerError));
        Assert.Null(await WipeCommand.ResolveTargetsAsync(new[] { "SN-0009" }, "Room 101", null, null, Service(failing)));
    }

    [Fact]
    public void ALedgineRefusalNamesTheValueAndListsTheCandidates()
    {
        Assert.Equal(new[] { "[red]No Ledgine location exactly matches 'Room 1'[/]", "  Main / Room 10", "  Main / Room 11" },
            WipeCommand.TargetLookupRefusal(new InventoryTargetLookup.NoLocation("Room 1", new[] { "Main / Room 10", "Main / Room 11" }), "Ledgine"));
        Assert.Equal("[red]'Book' matches more than one Ledgine model[/]",
            WipeCommand.TargetLookupRefusal(new InventoryTargetLookup.AmbiguousModel("Book", Array.Empty<string>()), "Ledgine")![0]);
        Assert.Null(WipeCommand.TargetLookupRefusal(new InventoryTargetLookup.Serials(Array.Empty<string>(), 0), "Ledgine"));
    }

    [Fact]
    public async Task WipeOnSnipeItStillGoesOnAfterAMiss()
    {
        var recorder = new SnipeRecorder();
        using var snipe = new SnipeService("https://snipe.example.com", apiKey: null, cacheMinutes: 5,
            oidcAudience: "api://00000000-0000-0000-0000-000000000002", transport: recorder);
        var targets = await WipeCommand.ResolveTargetsAsync(new[] { "SN-0009" }, "Nowhere", null, null, new SnipeAssetSource(snipe));
        Assert.Equal(new[] { "SN-0009" }, targets);
        var miss = Assert.IsType<InventoryTargetLookup.NoLocation>(await new SnipeAssetSource(snipe).TargetSerialsAsync("Nowhere", null));
        Assert.Empty(miss.Candidates);
    }

    [Fact]
    public async Task WipeTargetingOnSnipeItIsUnchanged()
    {
        var recorder = new SnipeRecorder(url =>
            url.StartsWith("/api/v1/locations")
                ? """{"total":2,"rows":[{"id":2,"name":"Room 101 Annex"},{"id":3,"name":"Room 101"}]}"""
                : url.StartsWith("/api/v1/hardware")
                    ? """{"total":2,"rows":[{"id":1,"asset_tag":"LT-0001","serial":"SN-0001"},{"id":2,"asset_tag":"LT-0002","serial":""}]}"""
                    : """{"total":0,"rows":[]}""");
        using var snipe = new SnipeService("https://snipe.example.com", apiKey: null, cacheMinutes: 5,
            oidcAudience: "api://00000000-0000-0000-0000-000000000002", transport: recorder);

        var lookup = await new SnipeAssetSource(snipe).TargetSerialsAsync("room 101", "7");

        var found = Assert.IsType<InventoryTargetLookup.Serials>(lookup);
        Assert.Equal(new[] { "SN-0001" }, found.Values);
        Assert.Equal(1, found.SkippedWithoutSerial);
        Assert.Contains(recorder.Urls, u => u.StartsWith("/api/v1/locations") && u.Contains("search=room%20101"));
        Assert.Contains(recorder.Urls, u => u.StartsWith("/api/v1/hardware") && u.Contains("location_id=3") && u.Contains("model_id=7"));
        Assert.DoesNotContain(recorder.Urls, u => u.StartsWith("/api/v1/models"));
    }

    [Fact]
    public async Task WipeWithNoInventorySaysSoAndKeepsTheSerialsGiven()
    {
        var targets = await WipeCommand.ResolveTargetsAsync(new[] { "SN-0009" }, "Room 101", null, null, null);
        Assert.Equal(new[] { "SN-0009" }, targets);
    }

    // MARK: - Sign-in, modules and onboarding

    [Fact]
    public void WithLedgineSelectedTheSignInPanelListsLedgineNotSnipeIt()
    {
        var auth = new AuthManager(LedgineConfig(), AppEdition.FleetMate);
        Assert.Contains(AuthSystemId.Ledgine, auth.Systems.Keys);
        Assert.DoesNotContain(AuthSystemId.Snipe, auth.Systems.Keys);
        Assert.Equal(AuthCategory.Inventory, AuthSystemId.Ledgine.Category());
        Assert.Equal("Ledgine", AuthSystemId.Ledgine.DisplayName());
    }

    [Fact]
    public void WithSnipeItSelectedTheSignInPanelIsUnchanged()
    {
        var auth = new AuthManager(SnipeConfig(), AppEdition.FleetMate);
        Assert.Contains(AuthSystemId.Snipe, auth.Systems.Keys);
        Assert.DoesNotContain(AuthSystemId.Ledgine, auth.Systems.Keys);
    }

    [Fact]
    public async Task TheLedgineSignInCheckAsksWhoTheOperatorIs()
    {
        var fake = new FakeLedgine(sent => sent.Path == "me" ? Json("""{"person":{"name":"Example Person"}}""") : null);
        var auth = new AuthManager(LedgineConfig(), AppEdition.FleetMate) { LedgineTransport = fake };

        await auth.RecheckAsync(AuthSystemId.Ledgine, null, null, null, null);

        var state = auth.Systems[AuthSystemId.Ledgine].State;
        Assert.Equal((AuthStateKind.Valid, "Example Person"), (state.Kind, state.User));
        Assert.Equal("me", Assert.Single(fake.Requests).Path);
    }

    [Fact]
    public async Task ARefusedLedgineSignInIsReportedAsFailed()
    {
        var fake = new FakeLedgine(_ => throw new HttpRequestException("HTTP 403: forbidden", null, HttpStatusCode.Forbidden));
        var auth = new AuthManager(LedgineConfig(), AppEdition.FleetMate) { LedgineTransport = fake };
        await auth.RecheckAsync(AuthSystemId.Ledgine, null, null, null, null);
        Assert.Equal(AuthStateKind.Failed, auth.Systems[AuthSystemId.Ledgine].State.Kind);
    }

    [Fact]
    public void TheInventoryModuleNeedsTheSelectedBackendsAddress()
    {
        Assert.True(AppModules.IsConfigured("Inventory", LedgineConfig()));
        Assert.False(AppModules.IsConfigured("Inventory", new FleetMateConfig { InventoryBackend = "ledgine", SnipeUrl = "https://snipe.example.com" }));
        Assert.True(AppModules.IsConfigured("Inventory", SnipeConfig()));
    }

    [Fact]
    public void OnboardingAsksForLedginesEndpointsInsteadOfSnipeIts()
    {
        var none = new HashSet<string>();
        var ledgine = SetupWizardPlan.ConnectionSections(none, LedgineConfig()).Single(s => s.Title == "Inventory");
        Assert.Equal(new[] { "LedgineUrl", "LedgineOidcAudience" }, ledgine.Fields.Select(f => f.Key));
        Assert.Contains("Ledgine", ledgine.Description);

        var snipe = SetupWizardPlan.ConnectionSections(none, SnipeConfig()).Single(s => s.Title == "Inventory");
        Assert.Equal(new[] { "SnipeUrl" }, snipe.Fields.Select(f => f.Key));
        Assert.Equal(snipe.Fields, SetupWizardPlan.ConnectionSections(none).Single(s => s.Title == "Inventory").Fields);

        Assert.False(SetupWizardPlan.NeededAtLaunch(new FleetMateConfig { InventoryBackend = "ledgine", LedgineUrl = "https://ledgine.example.com" }, false));
    }

    // MARK: - Provider

    [Fact]
    public async Task TheLedgineProviderListsAndFindsItems()
    {
        var fake = new FakeLedgine(sent => sent.Path switch
        {
            "items" => Json($"[{Item}]"),
            "items/42" => Json(Item),
            "items/lookup" => Json(Item),
            _ => null,
        });
        var provider = new LedgineAssetProvider(LedgineConfig(), fake);

        var all = await provider.ListAssetsAsync();
        Assert.Equal(("42", "ledgine", "LT-0001"), (all[0].Id, all[0].ProviderId, all[0].AssetTag));
        Assert.Equal("16", all[0].CustomFields!["Memory (GB)"]);
        Assert.Equal("LT-0001", (await provider.GetAssetAsync("42"))?.AssetTag);
        Assert.Null(await provider.GetAssetAsync("not-a-number"));
        Assert.Equal("42", (await provider.GetAssetByTagAsync("LT-0001"))?.Id);
    }

    [Fact]
    public void SettingsAreReadFromTheConfigFile()
    {
        var config = FleetMateConfig.FromYaml("ledgine_url: https://a.example.com\nledgine_oidc_audience: api://a\n")!;
        Assert.Equal("https://a.example.com", config.LedgineUrl);
        Assert.Equal("api://a", config.LedgineOidcAudience);
    }

    // MARK: - What a Ledgine request needs beyond Snipe-IT's

    private static InventoryApi.Response Answer(string body, string? etag = null) =>
        new(200, Encoding.UTF8.GetBytes(body), "application/json", etag);

    private const string TwoDomains =
        """[{"id":"00000000-0000-4000-8000-000000000001","slug":"lab","name":"The lab"},{"id":"00000000-0000-4000-8000-000000000002","slug":"press","name":"The press"}]""";

    [Fact]
    public async Task AListIsReadInTheOnlyDomainThePersonSees()
    {
        var api = new FakeLedgine(_ => Answer("""[{"id":"00000000-0000-4000-8000-000000000001","slug":"lab","name":"The lab"}]"""));
        var path = await LedgineRequest.FillDomainAsync("deployment-waves?domain_id={domain}", [], null, api);
        Assert.Equal("deployment-waves?domain_id=00000000-0000-4000-8000-000000000001", path);
        Assert.Equal("domains", Assert.Single(api.Requests).Path);
    }

    [Fact]
    public async Task SeveralDomainsNeedOneNamed()
    {
        var api = new FakeLedgine(_ => Answer(TwoDomains));
        var refused = await Assert.ThrowsAsync<ArgumentException>(() => LedgineRequest.DomainIdAsync(null, api));
        Assert.Contains("lab, press", refused.Message);
        Assert.Equal("00000000-0000-4000-8000-000000000002", await LedgineRequest.DomainIdAsync("Press", api));
        Assert.Equal("00000000-0000-4000-8000-000000000001", await LedgineRequest.DomainIdAsync("the lab", api));
        await Assert.ThrowsAsync<ArgumentException>(() => LedgineRequest.DomainIdAsync("other", api));
    }

    [Fact]
    public async Task ADomainGivenAsAQueryIsLeftAlone()
    {
        var api = new FakeLedgine(_ => null);
        Assert.Equal("lease-buyouts",
            await LedgineRequest.FillDomainAsync("lease-buyouts?domain_id={domain}", [new("domain_id", "x")], null, api));
        Assert.Empty(api.Requests);
    }

    [Fact]
    public async Task AChangeCarriesTheVersionOrIsNotMade()
    {
        var headers = await LedgineRequest.VersionHeadersAsync("maintenances/a", new FakeLedgine(_ => Answer("{}", "W/\"a-3\"")));
        Assert.Equal("W/\"a-3\"", headers["If-Match"]);
        await Assert.ThrowsAsync<ArgumentException>(
            () => LedgineRequest.VersionHeadersAsync("maintenances/a", new FakeLedgine(_ => Answer("{}"))));
    }
}
