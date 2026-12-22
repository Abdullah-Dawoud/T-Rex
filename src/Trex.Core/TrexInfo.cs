using System.Reflection;

namespace Trex.Core;

public static class TrexInfo
{
    public const string ProductName = "Trex";
    public const string DisplayName = "T-Rex"; // shown in the UI; ProductName stays "Trex" because it names data folders

    /// <summary>GitHub repository that publishes T-Rex releases and the skill catalog.</summary>
    public const string Repository = "Abdullah-Dawoud/T-rex";

    /// <summary>macOS bundle id of the app and the label of its start entry.</summary>
    public const string MacBundleId = "io.github.abdullah-dawoud.trex";

    public static string Version { get; } = ReadVersion();

    /// <summary>
    /// The commit this build was made from, short form. A version number is the same on every build of a version, so it
    /// cannot tell a tester whether they are looking at the fix; this can.
    /// </summary>
    public static string BuildId { get; } = ReadBuildId();

    /// <summary>The version and the build id together, for a screen that has to say which build is running.</summary>
    public static string VersionLine => BuildId.Length == 0 ? Version : Version + " (build " + BuildId + ")";

    private static string ReadBuildId() =>
        typeof(TrexInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(item => item.Key == "TrexBuildId")?.Value?.Trim() ?? "";

    private static string ReadVersion()
    {
        var informational = typeof(TrexInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        return informational.Split('+')[0];
    }

    /// <summary>Compares dotted versions ("2.0.0" &lt; "2.1.0"); suffixes are ignored. Returns -1, 0 or 1.</summary>
    public static int CompareVersions(string a, string b)
    {
        static int[] Parts(string value) => value.TrimStart('v', 'V').Split('-', '+')[0].Split('.').Select(part => int.TryParse(part, out var number) ? number : 0).ToArray();
        var x = Parts(a);
        var y = Parts(b);
        for (var index = 0; index < Math.Max(x.Length, y.Length); index++)
        {
            var left = index < x.Length ? x[index] : 0;
            var right = index < y.Length ? y[index] : 0;
            if (left != right) return left < right ? -1 : 1;
        }
        return 0;
    }
}
