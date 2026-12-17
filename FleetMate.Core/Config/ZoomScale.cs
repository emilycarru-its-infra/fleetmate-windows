namespace FleetMate.Core.Config;

/// <summary>
/// The zoom saved before zoom and Text size were one setting. Read once to carry
/// it over; <see cref="FleetMate.Core.Config.AppTextScale"/> owns the range and step.
/// </summary>
public static class ZoomScale
{
    public const double Min = 0.9;
    public const double Max = 1.6;
    public const double Default = 1.0;

    public static double Clamp(double value) => Math.Round(Math.Min(Max, Math.Max(Min, value)), 2);

    public static string StatePath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FleetMate", "zoom.txt");

    /// <summary>
    /// The text size to carry over from a zoom saved before the two were
    /// joined: only when no text size is set yet and the old zoom was not the
    /// default; null when there is nothing to carry.
    /// </summary>
    public static double? CarryOver(bool hasTextScale, Func<double> loadLegacy)
    {
        if (hasTextScale) return null;
        var legacy = loadLegacy();
        return Math.Abs(legacy - Default) > 0.001 ? AppTextScale.Clamp(legacy) : null;
    }

    public static double Load()
    {
        try
        {
            return double.TryParse(System.IO.File.ReadAllText(StatePath).Trim(),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value)
                ? Clamp(value)
                : Default;
        }
        catch (Exception)
        {
            return Default;
        }
    }

    public static void Save(double value)
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(StatePath)!);
            System.IO.File.WriteAllText(StatePath, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Could not save the zoom level");
        }
    }
}
