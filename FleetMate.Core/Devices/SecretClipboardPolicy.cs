using System.Security.Cryptography;
using System.Text;

namespace FleetMate.Core.Devices;

/// <summary>
/// How long a copied secret stays on the clipboard and how it is recognised
/// again, the same in both apps: only a hash of the value is kept, so the
/// clipboard is cleared only if it still holds what was copied.
/// </summary>
public static class SecretClipboardPolicy
{
    public static readonly TimeSpan ClearAfter = TimeSpan.FromSeconds(60);

    public static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
