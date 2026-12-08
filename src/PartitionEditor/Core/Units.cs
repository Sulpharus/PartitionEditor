using System.Globalization;
using System.Text.RegularExpressions;

namespace PartitionEditor.Core;

/// <summary>Byte-size formatting and parsing. Uses binary units (1 GiB = 1024^3), labelled as such.</summary>
public static partial class Units
{
    public const long KiB = 1024;
    public const long MiB = 1024 * KiB;
    public const long GiB = 1024 * MiB;
    public const long TiB = 1024 * GiB;

    public static string Format(long bytes)
    {
        if (bytes < 0) return "-" + Format(-bytes);
        if (bytes >= TiB) return (bytes / (double)TiB).ToString("0.##", CultureInfo.InvariantCulture) + " TiB";
        if (bytes >= GiB) return (bytes / (double)GiB).ToString("0.##", CultureInfo.InvariantCulture) + " GiB";
        if (bytes >= MiB) return (bytes / (double)MiB).ToString("0.#", CultureInfo.InvariantCulture) + " MiB";
        if (bytes >= KiB) return (bytes / (double)KiB).ToString("0.#", CultureInfo.InvariantCulture) + " KiB";
        return bytes + " B";
    }

    /// <summary>Formats in decimal units too, because drive vendors label disks that way (1 TB = 10^12).</summary>
    public static string FormatBoth(long bytes)
    {
        double gb = bytes / 1e9;
        string dec = gb >= 1000 ? (gb / 1000).ToString("0.##", CultureInfo.InvariantCulture) + " TB" : gb.ToString("0.#", CultureInfo.InvariantCulture) + " GB";
        return $"{Format(bytes)} ({dec})";
    }

    [GeneratedRegex(@"^\s*([0-9]+(?:[.,][0-9]+)?)\s*([kmgt]i?b?|b)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex SizeRegex();

    /// <summary>Parses "500", "500 MiB", "1.5 GiB", "2T". Bare numbers are MiB. Returns false on junk.</summary>
    public static bool TryParse(string? text, out long bytes)
    {
        bytes = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var m = SizeRegex().Match(text);
        if (!m.Success) return false;
        if (!double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return false;
        string unit = m.Groups[2].Success ? m.Groups[2].Value.ToUpperInvariant() : "M";
        long mult = unit[0] switch
        {
            'B' => 1,
            'K' => KiB,
            'M' => MiB,
            'G' => GiB,
            'T' => TiB,
            _ => MiB
        };
        bytes = (long)Math.Round(v * mult);
        return bytes > 0;
    }

    public static long AlignDown(long value, long alignment) => value / alignment * alignment;
    public static long AlignUp(long value, long alignment) => (value + alignment - 1) / alignment * alignment;
}
