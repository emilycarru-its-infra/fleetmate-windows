using System.Text.RegularExpressions;

namespace FleetMate.Core.Config;

/// <summary>
/// The names Ledgine's settings had before the product took that name, so a settings file, a
/// registry value, a policy or an environment written earlier still works.
/// <para>
/// This is the only place that knows them. They are read up to and including
/// <see cref="LastDay"/>; after it this file, its tests and its callers' uses are removed.
/// Mirrors EarlierSettingNames.swift.
/// </para>
/// </summary>
public static class EarlierSettingNames
{
    /// <summary>The last day, in UTC, on which the earlier names are read.</summary>
    public static readonly DateOnly LastDay = new(2027, 1, 31);

    private const string EarlierName = "Cellarum";
    private const string CurrentName = "Ledgine";

    private static readonly Regex YamlKey = new(
        @"^cellarum(?<rest>_url|_oidc_audience|_api_key|Url|OidcAudience|ApiKey)(?=\s*:)", RegexOptions.CultureInvariant);

    private static readonly Regex YamlBackend = new(
        @"^(?<key>(?:inventory_backend|inventoryBackend)\s*:\s*)(?<quote>[""']?)\s*cellarum\s*\k<quote>(?=\s*(?:#.*)?$)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static bool AreRead(DateOnly? day = null) => (day ?? DateOnly.FromDateTime(DateTime.UtcNow)) <= LastDay;

    /// <summary>A config.yaml under the names used now. A setting already present under its name now wins.</summary>
    public static string Yaml(string yaml, DateOnly? day = null)
    {
        if (!AreRead(day)) return yaml;
        var lines = yaml.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = YamlBackend.Replace(lines[i].TrimEnd('\r'), "${key}ledgine");
            if (YamlKey.Match(line) is { Success: true } key)
            {
                var name = "ledgine" + key.Groups["rest"].Value;
                line = lines.Any(other => other.StartsWith(name + ":", StringComparison.Ordinal)) ? "" : name + line[key.Length..];
            }
            lines[i] = line;
        }
        return string.Join('\n', lines);
    }

    /// <summary>A registry or policy reader that answers a setting's name now from its earlier one too.</summary>
    public static Func<string, object?> Registry(Func<string, object?> read, DateOnly? day = null) => !AreRead(day)
        ? read
        : name => Value(name, read(name) switch
        {
            null or "" when name.StartsWith(CurrentName, StringComparison.Ordinal) => read(EarlierName + name[CurrentName.Length..]),
            var found => found,
        });

    /// <summary>An environment variable, by its name now and then its earlier one.</summary>
    public static string? Variable(string name, Func<string, string?>? read = null, DateOnly? day = null)
    {
        read ??= Environment.GetEnvironmentVariable;
        var prefix = CurrentName.ToUpperInvariant() + "_";
        var found = read(name);
        if (!AreRead(day)) return found;
        if (string.IsNullOrWhiteSpace(found) && name.StartsWith(prefix, StringComparison.Ordinal))
            found = read(EnvironmentPrefix + name[prefix.Length..]);
        return Value(name, found) as string;
    }

    /// <summary>A .env key's name now.</summary>
    public static string Key(string key, DateOnly? day = null) =>
        AreRead(day) && key.StartsWith(EnvironmentPrefix, StringComparison.Ordinal)
            ? CurrentName.ToUpperInvariant() + "_" + key[EnvironmentPrefix.Length..]
            : key;

    private static string EnvironmentPrefix => EarlierName.ToUpperInvariant() + "_";

    private static object? Value(string name, object? value) =>
        name is "InventoryBackend" or "FLEETMATE_INVENTORY_BACKEND"
        && value is string text && text.Trim().Equals(EarlierName, StringComparison.OrdinalIgnoreCase)
            ? CurrentName.ToLowerInvariant()
            : value;
}
