using System.Globalization;

namespace Trex.Core.Downloads;

/// <summary>Sizes, speeds and times in the words every download surface uses, so one file never reads two ways.</summary>
public static class DownloadText
{
    /// <summary>"820 KB", "46.3 MB", "2.53 GB": the units shops, browsers and download pages use.</summary>
    public static string Size(long bytes)
    {
        string In(double value, string unit) => value.ToString(unit == "GB" || unit == "TB" ? "0.##" : value < 100 && unit != "KB" ? "0.#" : "0", CultureInfo.InvariantCulture) + " " + unit;
        return bytes switch
        {
            <= 0 => "0 MB",
            < 1000 => bytes + " bytes",
            < 999_500 => In(bytes / 1e3, "KB"),
            < 999_500_000 => In(bytes / 1e6, "MB"),
            < 999_500_000_000 => In(bytes / 1e9, "GB"),
            _ => In(bytes / 1e12, "TB"),
        };
    }

    public static string Speed(double bytesPerSecond) => Size((long)bytesPerSecond) + "/s";

    public static string Left(TimeSpan left)
    {
        if (left < TimeSpan.FromSeconds(50)) return "less than a minute left";
        var minutes = (int)Math.Ceiling(left.TotalMinutes - 0.2);
        if (minutes < 60) return $"about {Math.Max(1, minutes)} min left";
        if (left > TimeSpan.FromHours(48)) return "more than two days left";
        return minutes % 60 == 0 ? $"about {minutes / 60} h left" : $"about {minutes / 60} h {minutes % 60} min left";
    }

    /// <summary>"1.6 GB of 2.53 GB · 63% · 2.4 MB/s · about 6 min left", with only what is known.</summary>
    public static string Progress(long bytes, long? total, double? speed = null, TimeSpan? left = null)
    {
        var parts = new List<string>();
        if (total is > 0) { parts.Add($"{Size(bytes)} of {Size(total.Value)}"); parts.Add(Percent(bytes, total.Value) + "%"); }
        else parts.Add(bytes > 0 ? Size(bytes) + " so far · full size unknown" : "size unknown");
        if (speed is > 1024) parts.Add(Speed(speed.Value));
        if (left is { TotalSeconds: > 0 } time) parts.Add(Left(time));
        return string.Join(" · ", parts);
    }

    /// <summary>Rounded down: a file that is still arriving never reads 100%.</summary>
    public static int Percent(long bytes, long total) => (int)Math.Clamp(Math.Floor(100d * bytes / total), 0, 100);
}
