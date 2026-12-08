namespace FleetMate.GUI.Views.Shared;

/// <summary>
/// The zoom saved before zoom and Text size were one setting. Read once to carry
/// it over; <see cref="FleetMate.Core.Config.AppTextScale"/> owns the range and step.
/// </summary>
internal static class ZoomScale
{
    public const double Min = 0.9;
    public const double Max = 1.6;
    public const double Default = 1.0;

    public static double Clamp(double value) => Math.Round(Math.Min(Max, Math.Max(Min, value)), 2);

    public static string StatePath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FleetMate", "zoom.txt");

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
