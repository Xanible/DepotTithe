namespace DepotTithe.App.Formatting;

public static class ByteFormat
{
    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = Math.Abs((double)bytes);
        int idx = 0;
        while (value >= 1024.0 && idx < units.Length - 1)
        {
            value /= 1024.0;
            idx++;
        }

        string formatted = idx == 0 ? $"{Math.Abs(bytes):N0} B" : $"{value:F1} {units[idx]}";
        return bytes < 0 ? "-" + formatted : formatted;
    }

    public static string FormatSignedBytes(long delta) =>
        delta > 0 ? "+" + FormatBytes(delta) : FormatBytes(delta);

    public static string FormatPercent(double ratio) =>
        $"{Math.Clamp(ratio * 100.0, 0.0, 100.0):F1}%";
}
