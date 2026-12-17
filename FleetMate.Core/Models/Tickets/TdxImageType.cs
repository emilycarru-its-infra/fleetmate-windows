using System.Buffers.Binary;
using System.Text;

namespace FleetMate.Core.Models.Tickets;

/// <summary>
/// The image formats the app recognises by their first bytes. Only these are
/// shown, copied or saved; a server's Content-Type and a URL's extension are
/// never trusted.
/// </summary>
public enum TdxImageType { Png, Jpeg, Gif, Heic, Webp, Tiff }

public static class TdxImageTypes
{
    public static string Extension(this TdxImageType type) => type == TdxImageType.Jpeg ? "jpg" : type.ToString().ToLowerInvariant();

    public static TdxImageType? Sniff(ReadOnlySpan<byte> data)
    {
        static bool Starts(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> prefix, int offset = 0) =>
            bytes.Length >= offset + prefix.Length && bytes.Slice(offset, prefix.Length).SequenceEqual(prefix);

        var head = data.Length > 16 ? data[..16] : data;
        if (Starts(head, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return TdxImageType.Png;
        if (Starts(head, [0xFF, 0xD8, 0xFF])) return TdxImageType.Jpeg;
        if (Starts(head, "GIF87a"u8) || Starts(head, "GIF89a"u8)) return TdxImageType.Gif;
        if (Starts(head, "RIFF"u8) && Starts(head, "WEBP"u8, 8)) return TdxImageType.Webp;
        if (Starts(head, [0x49, 0x49, 0x2A, 0x00]) || Starts(head, [0x4D, 0x4D, 0x00, 0x2A])) return TdxImageType.Tiff;
        if (head.Length >= 12 && Starts(head, "ftyp"u8, 4))
        {
            var brand = Encoding.ASCII.GetString(head.Slice(8, 4));
            if (brand is "heic" or "heix" or "hevc" or "hevx" or "mif1" or "msf1") return TdxImageType.Heic;
        }
        return null;
    }

    /// <summary>
    /// The picture's size read from its header, for the formats that state it
    /// there (PNG, GIF, JPEG, WebP); null for the others and for a header too
    /// short to say. Read so a huge picture is refused before it is decoded.
    /// </summary>
    public static (long Width, long Height)? PixelSize(ReadOnlySpan<byte> data) => Sniff(data) switch
    {
        TdxImageType.Png when data.Length >= 24 =>
            (BinaryPrimitives.ReadUInt32BigEndian(data[16..]), BinaryPrimitives.ReadUInt32BigEndian(data[20..])),
        TdxImageType.Gif when data.Length >= 10 =>
            (BinaryPrimitives.ReadUInt16LittleEndian(data[6..]), BinaryPrimitives.ReadUInt16LittleEndian(data[8..])),
        TdxImageType.Jpeg => JpegSize(data),
        TdxImageType.Webp => WebpSize(data),
        _ => null,
    };

    private static (long, long)? JpegSize(ReadOnlySpan<byte> data)
    {
        var i = 2;
        while (i + 9 < data.Length)
        {
            if (data[i] != 0xFF) { i++; continue; }
            var marker = data[i + 1];
            if (marker == 0xFF) { i++; continue; }
            if (marker is 0x01 or (>= 0xD0 and <= 0xD9)) { i += 2; continue; }
            var length = BinaryPrimitives.ReadUInt16BigEndian(data[(i + 2)..]);
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                return (BinaryPrimitives.ReadUInt16BigEndian(data[(i + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(data[(i + 5)..]));
            if (length < 2) return null;
            i += 2 + length;
        }
        return null;
    }

    private static (long, long)? WebpSize(ReadOnlySpan<byte> data)
    {
        if (data.Length < 30) return null;
        var kind = Encoding.ASCII.GetString(data.Slice(12, 4));
        switch (kind)
        {
            case "VP8X":
                return (1 + (data[24] | data[25] << 8 | data[26] << 16), 1 + (data[27] | data[28] << 8 | data[29] << 16));
            case "VP8L":
                var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[21..]);
                return (1 + (bits & 0x3FFF), 1 + ((bits >> 14) & 0x3FFF));
            case "VP8 ":
                return (BinaryPrimitives.ReadUInt16LittleEndian(data[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(data[28..]) & 0x3FFF);
            default:
                return null;
        }
    }
}

/// <summary>Turning a URL into a file name that is safe to write.</summary>
public static class TdxImageFileNaming
{
    /// <summary>
    /// The base name (no extension) for an image fetched from <paramref name="url"/>:
    /// the <c>fileName=</c> query value TeamDynamix's viewer uses, else the last
    /// path component. When the URL names its file, that name is used or
    /// nothing is; an unsafe one does not fall through to the path.
    /// </summary>
    public static string? BaseName(Uri url)
    {
        var query = url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        foreach (var pair in query)
        {
            var eq = pair.IndexOf('=');
            if (eq > 0 && pair[..eq].Equals("filename", StringComparison.OrdinalIgnoreCase))
                return SanitizedBaseName(pair[(eq + 1)..]);
        }
        var last = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return last == null ? null : SanitizedBaseName(last);
    }

    /// <summary>
    /// Reduce <paramref name="raw"/> to a single ordinary file name without its
    /// extension, or null when nothing safe is left. Percent-encoding is decoded
    /// first (so <c>..%2F</c> is seen for what it is); anything with a separator,
    /// "..", a leading dot, a control character or a Windows-reserved name is
    /// refused rather than repaired.
    /// </summary>
    public static string? SanitizedBaseName(string raw)
    {
        var name = raw.Replace('+', ' ');
        for (var i = 0; i < 4 && name.Contains('%'); i++)
        {
            var decoded = Uri.UnescapeDataString(name);
            if (decoded == name) break;
            name = decoded;
        }
        if (name.Any(char.IsControl) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains("..")) return null;
        var dot = name.LastIndexOf('.');
        if (dot > 0) name = name[..dot];
        name = name.Trim().TrimEnd('.', ' ');
        if (name.Length == 0 || name.StartsWith('.') || name.Length > 80) return null;
        var stem = name.Split('.')[0].TrimEnd(' ');
        return Reserved.Contains(stem) ? null : name;
    }

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };
}
