using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FleetMate.Core.Models.Inventory;

/// <summary>
/// Maps Ledgine's records into the Snipe-IT shapes the Inventory tab, the
/// device lookup and the activity feed already render, so both backends reach
/// the views through one code path. Only facts Ledgine states are carried: a
/// Snipe-IT field with no Ledgine counterpart is left empty, never filled with
/// a guess. Mirrors LedgineAssetMapping.swift.
/// <list type="bullet">
/// <item>An item's <c>number</c> becomes the asset id. Ledgine accepts the
/// number wherever it takes an item id, so every later call can use it.</item>
/// <item>Hardware facts Ledgine keeps as columns (CPU, memory, hostname, …) and
/// the class's attributes become custom fields, whose <c>Field</c> is the name
/// a PATCH writes: the column, or <c>attributes.&lt;key&gt;</c>.</item>
/// </list>
/// </summary>
public static class LedgineAssetMapping
{
    // MARK: Items

    /// <summary>One Ledgine item as a Snipe-IT asset; null without a number.</summary>
    public static SnipeAsset? Asset(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || Int(Get(item, "number")) is not { } number) return null;

        var asset = new SnipeAsset
        {
            Id = number,
            Name = Str(Get(item, "name")) ?? Str(Get(item, "hostname")),
            AssetTag = Str(Get(item, "asset_tag")) ?? string.Empty,
            Serial = Str(Get(item, "serial")),
            Notes = Str(Get(item, "notes")),
            PurchaseDate = Date(Get(item, "purchase_date")),
            NextAuditDate = Stamp(Get(item, "next_audit_on")),
            WarrantyExpires = Date(Get(item, "warranty_end")),
            AssetEolDate = Date(Get(item, "end_of_life")),
            DecommissionDate = Date(Get(item, "decommission_on")),
            LeaseEndDate = Date(Get(item, "lease_end")),
            CreatedAt = Stamp(Get(item, "created_at")),
            UpdatedAt = Stamp(Get(item, "updated_at")),
            LastCheckout = Stamp(Get(Get(item, "open_loan"), "checked_out_at")),
            PurchaseCost = Text(Get(item, "purchase_cost")),
            PoNumber = Str(Get(item, "po_number")),
            InvoiceNumber = Str(Get(item, "invoice_number")),
            LeaseUsage = Str(Get(item, "usage")),
            LeaseArea = Str(Get(item, "area")),
        };

        var model = Get(item, "model");
        if (Str(Get(model, "name")) is { } modelName) asset.Model = new SnipeRef { Name = modelName };
        if (Str(Get(Get(model, "manufacturer"), "name")) is { } maker) asset.Manufacturer = new SnipeRef { Name = maker };
        if (Str(Get(Get(item, "class"), "name")) is { } className) asset.Category = new SnipeRef { Name = className };

        asset.AssignedTo = Holder(item);
        var status = Get(item, "status");
        if (Str(Get(status, "name")) is { } statusName)
        {
            // As in Snipe-IT: anything checked out is deployed, whatever its status.
            var meta = asset.AssignedTo != null ? "deployed" : StatusMeta(Str(Get(status, "stage")));
            asset.StatusLabel = new SnipeStatusLabel
            {
                Name = statusName,
                StatusMeta = meta,
                // Snipe-IT's type has no "deployed": an item in use is deployable.
                StatusType = meta == "deployed" ? "deployable" : meta,
            };
        }

        if (Place(Get(item, "location")) is { } location) asset.Location = new SnipeRef { Name = location };
        if (Place(Get(item, "home_location")) is { } home) asset.RtdLocation = new SnipeRef { Name = home };

        if (Str(Get(Get(item, "supplier"), "name")) is { } supplier) asset.Supplier = new SnipeRef { Name = supplier };
        if (Get(item, "requestable") is { ValueKind: JsonValueKind.True or JsonValueKind.False } requestable)
            asset.Requestable = requestable.GetBoolean();

        var fields = new Dictionary<string, SnipeCustomField>();
        foreach (var (key, label, group) in ColumnFields)
        {
            if (Text(Get(item, key)) is not { } value) continue;
            fields[label] = new SnipeCustomField { Field = key, Value = value, FieldGroup = group };
        }
        if (Get(item, "attributes") is { ValueKind: JsonValueKind.Object } attributes)
        {
            foreach (var attribute in attributes.EnumerateObject())
            {
                if (Text(attribute.Value) is not { } value) continue;
                var label = SnipeHistory.FieldLabel(attribute.Name);
                if (fields.ContainsKey(label)) continue;
                fields[label] = new SnipeCustomField { Field = $"attributes.{attribute.Name}", Value = value };
            }
        }
        if (fields.Count > 0) asset.CustomFields = fields;
        return asset;
    }

    /// <summary>
    /// Who or what has the item, as Snipe-IT's assigned_to: the assignee, or the
    /// person, location or other asset its open loan is to; null when it is not
    /// checked out.
    /// </summary>
    private static SnipeAssignee? Holder(JsonElement item)
    {
        var loan = Get(item, "open_loan");
        foreach (var person in new[] { Get(item, "assignee"), Get(loan, "person") })
        {
            if (Str(Get(person, "name")) is not { } name) continue;
            return new SnipeAssignee
            {
                Name = name,
                Type = "user",
                Username = Str(Get(person, "username")),
                Email = Str(Get(person, "email")),
                EmployeeNumber = Str(Get(person, "employee_number")),
            };
        }
        if (Place(Get(loan, "location")) is { } place) return new SnipeAssignee { Name = place, Type = "location" };
        var other = Get(loan, "target_item");
        return (Str(Get(other, "name")) ?? Str(Get(other, "asset_tag"))) is { } asset
            ? new SnipeAssignee { Name = asset, Type = "asset" } : null;
    }

    /// <summary>Every item of a list that has a number, as Snipe-IT assets.</summary>
    public static List<SnipeAsset> Assets(JsonElement items) =>
        items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().Select(Asset).OfType<SnipeAsset>().ToList()
            : new List<SnipeAsset>();

    /// <summary>
    /// Hardware and management facts Ledgine keeps as item columns, shown as the
    /// custom fields Snipe-IT kept them in, in the same groups.
    /// </summary>
    public static readonly IReadOnlyList<(string Key, string Label, string Group)> ColumnFields = new[]
    {
        ("hostname", "Hostname", "networking"),
        ("cpu", "CPU", "specs"),
        ("gpu", "GPU", "specs"),
        ("chip", "Chip", "specs"),
        ("memory_gb", "Memory (GB)", "specs"),
        ("storage_gb", "Storage (GB)", "specs"),
        ("display", "Display", "specs"),
        ("display_resolution", "Display Resolution", "specs"),
        ("colour", "Colour", "specs"),
        ("imei", "IMEI", "identity"),
        ("enrollment_status", "Enrollment Status", "management"),
        ("fleet", "Fleet", "management"),
        ("catalog", "Catalog", "management"),
        ("order_number", "Order Number", "procurement"),
    };

    /// <summary>Ledgine item columns that hold whole numbers, for a field edit.</summary>
    private static readonly HashSet<string> IntegerColumns = new() { "memory_gb", "storage_gb" };

    /// <summary>Item columns a field edit may write as text.</summary>
    private static readonly HashSet<string> TextColumns = ColumnFields.Select(c => c.Key)
        .Where(k => !IntegerColumns.Contains(k))
        .Concat(new[] { "name", "serial", "asset_tag", "notes", "po_number", "invoice_number", "usage", "area" })
        .ToHashSet();

    /// <summary>
    /// The PATCH body for one field edit, or null when the field is not one a
    /// FleetMate edit can write on Ledgine. An empty value clears the field.
    /// </summary>
    public static JsonObject? PatchBody(string field, string value)
    {
        var trimmed = value.Trim();
        JsonNode? Value() => trimmed.Length == 0 ? null : JsonValue.Create(trimmed);

        if (field.StartsWith("attributes.", StringComparison.Ordinal))
        {
            var key = field["attributes.".Length..];
            if (key.Length == 0) return null;
            return new JsonObject { ["attributes"] = new JsonObject { [key] = Value() } };
        }
        if (IntegerColumns.Contains(field))
        {
            if (trimmed.Length == 0) return new JsonObject { [field] = null };
            return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
                ? new JsonObject { [field] = number }
                : null;
        }
        // Snipe-IT's names for the same columns, as the detail's rows send them.
        var column = field switch { "lease_usage" => "usage", "lease_area" => "area", _ => field };
        if (!TextColumns.Contains(column)) return null;
        if (column == "asset_tag" && trimmed.Length == 0) return null;
        return new JsonObject { [column] = Value() };
    }

    /// <summary>The choices of a class's select fields, by the name an edit writes.</summary>
    internal static void AddClassOptions(Dictionary<string, List<string>> options, JsonElement? fields)
    {
        if (fields is not { ValueKind: JsonValueKind.Array } list) return;
        foreach (var field in list.EnumerateArray())
            if (Str(Get(field, "type")) == "select" && Str(Get(field, "key")) is { } key && Texts(Get(field, "options")) is { Count: > 0 } values)
                options[$"attributes.{key}"] = values;
    }

    /// <summary>
    /// A domain's own lists for usage, catalog and area, under the column and
    /// under Snipe-IT's name for it, which the detail's rows send.
    /// </summary>
    internal static void AddDomainOptions(Dictionary<string, List<string>> options, JsonElement? config)
    {
        var lists = Get(config, "item_values");
        foreach (var (column, names) in new[]
                 {
                     ("usage", new[] { "usage", "lease_usage" }),
                     ("area", new[] { "area", "lease_area" }),
                     ("catalog", new[] { "catalog" }),
                 })
            if (Texts(Get(lists, column)) is { Count: > 0 } values)
                foreach (var name in names) options[name] = values;
    }

    private static List<string>? Texts(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().Select(v => Str(v)).OfType<string>().ToList() : null;

    /// <summary>
    /// Snipe-IT's status meta for a Ledgine stage, which drives the status
    /// pill's colour and the lifecycle filters.
    /// </summary>
    public static string? StatusMeta(string? stage) => stage switch
    {
        "in_stock" => "deployable",
        "in_use" => "deployed",
        "ordered" => "pending",
        "in_repair" => "undeployable",
        "retired" or "disposed" or "lost" => "archived",
        _ => null,
    };

    // MARK: Events

    /// <summary>
    /// One Ledgine event as a Snipe-IT activity row: a line of an asset's
    /// history, or of the inventory activity feed. Null without an id.
    /// </summary>
    public static SnipeActivity? Activity(JsonElement ev)
    {
        if (ev.ValueKind != JsonValueKind.Object || Long(Get(ev, "id")) is not { } id) return null;

        var actor = Actor(ev);
        var row = new SnipeActivity
        {
            // Snipe-IT's ids are 32-bit; Ledgine's event ids fit for a long while.
            Id = unchecked((int)id),
            ActionType = ActionName(Str(Get(ev, "type"))),
            CreatedBy = actor,
            Admin = actor,
            Target = Target(ev),
            CreatedAt = Stamp(Get(ev, "occurred_at")),
        };

        var meta = new JsonObject();
        if (Get(ev, "data") is { ValueKind: JsonValueKind.Object } data)
        {
            foreach (var change in data.EnumerateObject())
            {
                if (change.Value.ValueKind == JsonValueKind.Array && change.Value.GetArrayLength() == 2)
                    meta[change.Name] = new JsonObject
                    {
                        ["old"] = Text(change.Value[0]),
                        ["new"] = Text(change.Value[1]),
                    };
                else if (Text(change.Value) is { } value)
                    meta[change.Name] = value;
            }
        }
        if (meta.Count > 0) row.LogMeta = JsonSerializer.SerializeToElement(meta);

        var reference = Get(ev, "item");
        var subject = Str(Get(ev, "subject_type"));
        var isItem = reference is { ValueKind: JsonValueKind.Object } || subject == "item";
        row.Item = new SnipeActivityItem
        {
            Id = Int(Get(reference, "number")) ?? 0,
            Name = Str(Get(ev, "subject_name")) ?? Str(Get(reference, "name")) ?? Str(Get(reference, "asset_tag")),
            Type = isItem ? "asset" : subject ?? "record",
        };
        return row;
    }

    /// <summary>Every event of a list that has an id, as activity rows.</summary>
    public static List<SnipeActivity> Activities(JsonElement events) =>
        events.ValueKind == JsonValueKind.Array
            ? events.EnumerateArray().Select(Activity).OfType<SnipeActivity>().ToList()
            : new List<SnipeActivity>();

    /// <summary><c>item.status_changed</c> reads as "status changed".</summary>
    public static string? ActionName(string? type)
    {
        if (string.IsNullOrEmpty(type)) return null;
        var verb = type.Split('.').Last();
        return (verb.Length > 0 ? verb : type).Replace('_', ' ');
    }

    private static SnipeAssignee? Actor(JsonElement ev)
    {
        if (Str(Get(Get(ev, "actor"), "name")) is { } name) return new SnipeAssignee { Name = name, Type = "user" };
        return Str(Get(ev, "actor_kind")) switch
        {
            "api_key" => new SnipeAssignee { Name = "API key", Type = "api_key" },
            "system" => new SnipeAssignee { Name = "Ledgine", Type = "system" },
            _ => null,
        };
    }

    private static SnipeAssignee? Target(JsonElement ev)
    {
        var target = Get(ev, "target");
        if (Str(Get(target, "name")) is not { } name) return null;
        var kind = Str(Get(target, "kind"));
        return new SnipeAssignee { Name = name, Type = kind == "person" ? "user" : kind ?? "" };
    }

    // MARK: Values

    /// <summary>A property of an object; null when the element is not an object or has no such property.</summary>
    public static JsonElement? Get(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(name, out var value) ? value : null;

    /// <summary>Text that is not blank, as it was sent; null otherwise.</summary>
    public static string? Str(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.String } e && !string.IsNullOrWhiteSpace(e.GetString()) ? e.GetString() : null;

    public static int? Int(JsonElement? value) => value switch
    {
        { ValueKind: JsonValueKind.Number } e when e.TryGetInt32(out var n) => n,
        { ValueKind: JsonValueKind.String } e when int.TryParse(e.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n,
        _ => null,
    };

    private static long? Long(JsonElement? value) => value switch
    {
        { ValueKind: JsonValueKind.Number } e when e.TryGetInt64(out var n) => n,
        { ValueKind: JsonValueKind.String } e when long.TryParse(e.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n,
        _ => null,
    };

    /// <summary>A scalar as display text; null for null, blank text, objects and lists.</summary>
    public static string? Text(JsonElement? value) => value switch
    {
        { ValueKind: JsonValueKind.String } => Str(value),
        { ValueKind: JsonValueKind.Number } e => e.GetRawText(),
        { ValueKind: JsonValueKind.True } => "Yes",
        { ValueKind: JsonValueKind.False } => "No",
        _ => null,
    };

    private static string? Place(JsonElement? location) => Str(Get(location, "name")) ?? Str(Get(location, "path"));

    private static SnipeDate? Date(JsonElement? value) =>
        Str(value) is { } raw ? new SnipeDate { Date = raw, Formatted = raw } : null;

    private static SnipeDateTime? Stamp(JsonElement? value) =>
        Str(value) is { } raw ? new SnipeDateTime { DateTime = raw, Formatted = LocalTime(raw) } : null;

    /// <summary>
    /// Ledgine's UTC time as this PC's own, written the way Snipe-IT shows one.
    /// A value that is not a time is shown as it came.
    /// </summary>
    public static string LocalTime(string raw, TimeZoneInfo? zone = null) =>
        raw.Contains('T') && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? TimeZoneInfo.ConvertTime(time, zone ?? TimeZoneInfo.Local).ToString("yyyy-MM-dd h:mm tt", CultureInfo.InvariantCulture)
            : raw;
}
