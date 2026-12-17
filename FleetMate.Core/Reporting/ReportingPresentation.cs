using FleetMate.Core.Development;
using FleetMate.Core.Models.Reporting;
using FleetMate.Core.Shared;

namespace FleetMate.Core.Reporting;

/// <summary>
/// Whether the configured ReportMate address is a real one. What is missing,
/// in the words Settings uses, is <see cref="ReportingSetupHint"/>.
/// </summary>
public static class ReportingSetup
{
    /// <summary>A placeholder address (an example.* one) means ReportMate is not really configured here.</summary>
    public static bool IsUsableUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) && !url.Contains("example", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// ReportMate's devices as the WinUI Reporting tab lists them: the search
/// global search runs too, the last-seen wording, the platform a device
/// reports, and the <c>reportmate://</c> link that opens its full report in
/// the ReportMate app.
/// </summary>
public static class ReportingDevices
{
    /// <summary>Days without a report after which a device counts as not seen, as the Devices tab counts stale check-ins.</summary>
    public const int StaleDays = 30;

    /// <summary>The fields global search and the tab's search match on.</summary>
    public static ReportingDevice Record(Device d) => new(
        d.SerialNumber,
        d.DisplayName,
        Blank(d.Hostname),
        Blank(d.Owner),
        Blank(d.AssetTag),
        Platform(d));

    /// <summary>Whether <paramref name="device"/> matches every word of <paramref name="query"/> in its name, serial, hostname, owner, asset tag, model or OS.</summary>
    public static bool Matches(Device device, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var haystack = string.Join(' ', device.DisplayName, device.SerialNumber, device.Hostname, device.Owner,
            device.AssetTag, device.Model, device.Manufacturer, device.OsVersion, device.Location);
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(w => haystack.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The devices that match, most recently seen first, then by name.</summary>
    public static List<Device> Filter(IEnumerable<Device> devices, string? query) => devices
        .Where(d => Matches(d, query))
        .OrderByDescending(d => d.LastSeen ?? DateTime.MinValue)
        .ThenBy(d => d.DisplayName, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    /// <summary>The device the toolbar's Enter opens: an exact serial, hostname or name first, else the first match.</summary>
    public static Device? BestMatch(IReadOnlyList<Device> devices, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        var q = query.Trim();
        return devices.FirstOrDefault(d =>
                   string.Equals(d.SerialNumber, q, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(d.Hostname, q, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(d.DisplayName, q, StringComparison.OrdinalIgnoreCase))
               ?? Filter(devices, q).FirstOrDefault();
    }

    /// <summary>The platform an OS string names: Windows, macOS, Linux, or null when it says neither.</summary>
    public static string? Platform(Device d)
    {
        var os = d.OsVersion ?? "";
        if (os.Contains("Windows", StringComparison.OrdinalIgnoreCase)) return "Windows";
        if (os.Contains("mac", StringComparison.OrdinalIgnoreCase)) return "macOS";
        if (os.Contains("Linux", StringComparison.OrdinalIgnoreCase) || os.Contains("Ubuntu", StringComparison.OrdinalIgnoreCase)) return "Linux";
        return null;
    }

    /// <summary>"just now", "5 min ago", "3 hours ago", "2 days ago", or the date past a week; "Never" with no report.</summary>
    public static string LastSeenText(DateTime? lastSeen, DateTime nowUtc)
    {
        if (lastSeen is not { } seen) return "Never";
        var age = nowUtc - seen.ToUniversalTime();
        if (age < TimeSpan.FromMinutes(1)) return "just now";
        if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes} min ago";
        if (age < TimeSpan.FromDays(1)) return $"{(int)age.TotalHours} hour{((int)age.TotalHours == 1 ? "" : "s")} ago";
        if (age < TimeSpan.FromDays(7)) return $"{(int)age.TotalDays} day{((int)age.TotalDays == 1 ? "" : "s")} ago";
        return seen.ToLocalTime().ToString("yyyy-MM-dd");
    }

    /// <summary>Not seen for more than <see cref="StaleDays"/> days, or never.</summary>
    public static bool IsStale(Device d, DateTime nowUtc) =>
        d.LastSeen is not { } seen || (nowUtc - seen.ToUniversalTime()).TotalDays > StaleDays;

    /// <summary>The device's full report in the ReportMate app: <c>reportmate://device/&lt;serial&gt;</c>.</summary>
    public static string ReportLink(string serial, string? tab = null) =>
        $"reportmate://device/{Uri.EscapeDataString(serial.Trim())}" + (string.IsNullOrEmpty(tab) ? "" : $"?tab={Uri.EscapeDataString(tab)}");

    /// <summary>The detail pane's rows: label and value, leaving out empty values.</summary>
    public static List<(string Label, string Value)> Details(Device d, DateTime nowUtc) => new List<(string, string?)>
    {
        ("Serial Number", d.SerialNumber),
        ("Hostname", d.Hostname),
        ("Owner", d.Owner),
        ("Asset Tag", d.AssetTag),
        ("Location", d.Location),
        ("Manufacturer", d.Manufacturer),
        ("Model", d.Model),
        ("Operating System", d.OsVersion),
        ("OS Build", d.OsBuild),
        ("Architecture", d.Architecture),
        ("IP Address", d.IpAddress),
        ("MAC Address", d.MacAddress),
        ("Catalog", d.Catalog),
        ("Cimian", d.CimianVersion),
        ("Last Seen", d.LastSeen is { } s ? $"{LastSeenText(s, nowUtc)} ({s.ToLocalTime():yyyy-MM-dd HH:mm})" : "Never"),
    }.Where(r => !string.IsNullOrWhiteSpace(r.Item2)).Select(r => (r.Item1, r.Item2!)).ToList();

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}

/// <summary>The filters a Reporting graph click applies: a search the list then shows.</summary>
public static class ReportingGraphCategory
{
    public const string Search = "Search";
    public const string Stale = "Stale";
}

/// <summary>
/// The Reporting strip: how many devices report and how recently, which
/// operating systems and manufacturers, all from ReportMate's device list.
/// </summary>
public static class ReportingGraphCards
{
    private static readonly ChartTone[] Tones =
        { ChartTone.Blue, ChartTone.Orange, ChartTone.Purple, ChartTone.Teal, ChartTone.Green, ChartTone.Brown, ChartTone.Indigo, ChartTone.Gray };

    /// <summary>Last seen: today, this week, this month, longer, never.</summary>
    public static List<ChartSlice> Recency(IEnumerable<Device> devices, DateTime nowUtc)
    {
        var buckets = new[] { "Last 24 hours", "Last 7 days", "Last 30 days", "Over 30 days", "Never" };
        var counts = new int[buckets.Length];
        foreach (var d in devices)
        {
            if (d.LastSeen is not { } seen) { counts[4]++; continue; }
            var days = (nowUtc - seen.ToUniversalTime()).TotalDays;
            counts[days <= 1 ? 0 : days <= 7 ? 1 : days <= 30 ? 2 : 3]++;
        }
        return buckets.Select((b, i) => new ChartSlice(b, counts[i])).Where(s => s.Value > 0).ToList();
    }

    /// <summary>Devices per value of <paramref name="key"/>, most first, top <paramref name="take"/>; blanks are "Unknown".</summary>
    public static List<ChartSlice> Breakdown(IEnumerable<Device> devices, Func<Device, string?> key, int take) => devices
        .GroupBy(d => string.IsNullOrWhiteSpace(key(d)) ? "Unknown" : key(d)!.Trim())
        .Select(g => new ChartSlice(g.Key, g.Count()))
        .OrderByDescending(s => s.Value).ThenBy(s => s.Label, StringComparer.CurrentCultureIgnoreCase)
        .Take(take)
        .ToList();

    public static List<GraphCard> Build(IReadOnlyCollection<Device> devices, bool loading, DateTime nowUtc)
    {
        var waiting = loading && devices.Count == 0;
        var recent = devices.Count(d => d.LastSeen is { } s && (nowUtc - s.ToUniversalTime()).TotalDays <= 1);
        var stale = devices.Count(d => ReportingDevices.IsStale(d, nowUtc));
        var cards = new List<GraphCard>
        {
            new(GraphCardKind.Kpis, "Reporting")
            {
                Kpis = new[]
                {
                    new GraphKpi("Devices Reporting", devices.Count.ToString("N0"), ChartTone.Blue, waiting, null),
                    new GraphKpi("Seen in 24 Hours", recent.ToString("N0"), ChartTone.Green, waiting, null),
                    new GraphKpi($"Not Seen in {ReportingDevices.StaleDays} Days", stale.ToString("N0"), ChartTone.Orange, waiting,
                        stale > 0 ? new GraphFilter(ReportingGraphCategory.Stale, "") : null),
                },
            },
        };

        var recency = Recency(devices, nowUtc);
        cards.Add(Chart(new GraphCard(GraphCardKind.Bars, "Last Seen")
        {
            Bars = recency.Select((s, i) => new GraphBar(s.Label, s.Value,
                s.Label is "Over 30 days" or "Never" ? ChartTone.Orange : ChartTone.Green, null, Describe(s))).ToList(),
        }, recency.Count > 0, loading));

        var os = Breakdown(devices, d => OsFamily(d.OsVersion), 6);
        cards.Add(Chart(new GraphCard(GraphCardKind.Donut, "Operating Systems")
        {
            Bars = os.Select((s, i) => new GraphBar(s.Label, s.Value, Tones[i % Tones.Length],
                s.Label == "Unknown" ? null : new GraphFilter(ReportingGraphCategory.Search, s.Label), Describe(s))).ToList(),
        }, os.Count > 0, loading));

        var makers = Breakdown(devices, d => d.Manufacturer, 8);
        cards.Add(Chart(new GraphCard(GraphCardKind.Bars, "Manufacturers")
        {
            Bars = makers.Select((s, i) => new GraphBar(s.Label, s.Value, Tones[i % Tones.Length],
                s.Label == "Unknown" ? null : new GraphFilter(ReportingGraphCategory.Search, s.Label), Describe(s))).ToList(),
        }, makers.Count > 0, loading));
        return cards;
    }

    /// <summary>An OS string to its family and major release: "Windows 11 Enterprise 24H2" reads "Windows 11".</summary>
    public static string? OsFamily(string? os)
    {
        if (string.IsNullOrWhiteSpace(os)) return null;
        var words = os.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length >= 2 && (words[0].Equals("Windows", StringComparison.OrdinalIgnoreCase) || words[0].Equals("macOS", StringComparison.OrdinalIgnoreCase))
            ? $"{words[0]} {words[1].Split('.')[0]}"
            : words[0];
    }

    private static string Describe(ChartSlice s) => $"{s.Label}, {s.Value:N0} device{(s.Value == 1 ? "" : "s")}";

    private static GraphCard Chart(GraphCard card, bool hasData, bool loading) =>
        hasData ? card with { Loading = loading }
        : loading ? card with { Loading = true, Body = GraphCardBody.Loading }
        : card with { Body = GraphCardBody.Empty, Message = "No ReportMate data" };
}

/// <summary>Fictional ReportMate devices for demo mode and the QA capture: DEMO- names and serials, example.edu owners.</summary>
public static class ReportingDemoData
{
    public static List<Device> Devices(DateTime nowUtc)
    {
        var rows = new (string Name, string Os, string Maker, string Model, string Owner, double HoursAgo)[]
        {
            ("DEMO-LAPTOP-01", "Windows 11 Enterprise 24H2", "Microsoft", "Surface Laptop 7", "alex.rivera", 0.2),
            ("DEMO-LAPTOP-02", "Windows 11 Enterprise 24H2", "Microsoft", "Surface Laptop 7", "sam.okafor", 3),
            ("DEMO-LAB-14", "Windows 11 Education 23H2", "Dell Inc.", "OptiPlex 7020", "", 20),
            ("DEMO-LAB-15", "Windows 11 Education 23H2", "Dell Inc.", "OptiPlex 7020", "", 26 * 24),
            ("DEMO-LAB-16", "Windows 10 Education 22H2", "Dell Inc.", "OptiPlex 7010", "", 45 * 24),
            ("DEMO-DESK-03", "Windows 11 Enterprise 24H2", "Lenovo", "ThinkCentre M90q", "casey.morgan", 2 * 24),
            ("DEMO-MAC-21", "macOS 15.1.1", "Apple", "MacBook Pro", "riley.chen", 1),
            ("DEMO-MINI-07", "macOS 14.7.1", "Apple", "Mac mini", "morgan.patel", 5 * 24),
        };
        return rows.Select((r, i) => new Device
        {
            Id = $"rm-demo-{i + 1}",
            DeviceId = $"rm-demo-{i + 1}",
            SerialNumber = $"DEMO-SN-R{i + 1:D3}",
            DeviceName = r.Name,
            Name = r.Name,
            Hostname = r.Name.ToLowerInvariant(),
            Owner = r.Owner.Length == 0 ? "" : r.Owner + "@example.edu",
            AssetTag = $"DEMO-TAG-{1000 + i}",
            Location = i < 3 ? "Demo Building A" : "Demo Building B",
            OsVersion = r.Os,
            OsBuild = r.Os.StartsWith("Windows", StringComparison.Ordinal) ? "26100.2314" : "",
            Architecture = r.Maker == "Apple" ? "arm64" : "x64",
            Manufacturer = r.Maker,
            Model = r.Model,
            Catalog = i % 3 == 0 ? "testing" : "production",
            IpAddress = $"192.0.2.{10 + i}",
            LastSeen = nowUtc.AddHours(-r.HoursAgo),
            CimianVersion = r.Maker == "Apple" ? "" : "2026.11.20.1200",
        }).ToList();
    }
}
