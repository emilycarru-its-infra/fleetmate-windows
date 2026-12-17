using FleetMate.Core.Config;
using Microsoft.Win32;
using Serilog;

namespace FleetMate.Core.Knowledge;

/// <summary>
/// Which Handbook cards the person has collapsed, remembered between runs as on
/// FleetMate for Mac (its "handbookRelatedExpanded"). A card is open until it is
/// collapsed. Kept in the edition's HKCU key under <c>handbook.collapsed.&lt;Card&gt;</c>.
/// </summary>
public sealed class HandbookCardState
{
    public const string RelatedCard = "related";

    private readonly Func<string, int?> _read;
    private readonly Action<string, int> _write;

    public HandbookCardState(Func<string, int?> read, Action<string, int> write)
    {
        _read = read;
        _write = write;
    }

    /// <summary>The state kept in the registry.</summary>
    public static HandbookCardState Persistent { get; } = new(ReadRegistry, WriteRegistry);

    /// <summary>A state that is forgotten at exit, for demo mode and the QA capture.</summary>
    public static HandbookCardState InMemory()
    {
        var values = new Dictionary<string, int>();
        return new HandbookCardState(k => values.TryGetValue(k, out var v) ? v : null, (k, v) => values[k] = v);
    }

    public static string PersistenceKey(string card) => $"handbook.collapsed.{card}";

    public bool IsExpanded(string card) => _read(PersistenceKey(card)) is not 1;

    public void SetExpanded(string card, bool expanded) => _write(PersistenceKey(card), expanded ? 0 : 1);

    private static int? ReadRegistry(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AppEdition.Current.UserRegistryPath);
            return key?.GetValue(name) as int?;
        }
        catch { return null; }
    }

    private static void WriteRegistry(string name, int value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(AppEdition.Current.UserRegistryPath);
            key.SetValue(name, value, RegistryValueKind.DWord);
        }
        catch (Exception ex) { Log.Debug(ex, "[handbook] Could not save {Name}", name); }
    }
}
