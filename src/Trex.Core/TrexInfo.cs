using System.Reflection;

namespace Trex.Core;

public static class TrexInfo
{
    public const string ProductName = "Trex";
    public const string DisplayName = "T-Rex"; // shown in the UI; ProductName stays "Trex" because it names data folders

    /// <summary>GitHub repository that publishes T-Rex releases and the skill catalog.</summary>
    public const string Repository = "Abdullah-Dawoud/T-rex";

    /// <summary>
    /// Earlier names of the same repository (migration only: install markers
    /// written by earlier installers are rewritten to <see cref="Repository"/>).
    /// </summary>
    public static IReadOnlyList<string> LegacyRepositories => LegacyNames.Repositories;

    /// <summary>
    /// Every earlier name of the product, kept only for migration and for installs that still use them. Nothing new is named with these.
    /// </summary>
    public static class LegacyNames
    {
        /// <summary>Earlier repository names. GitHub redirects them to <see cref="Repository"/>.</summary>
        public static IReadOnlyList<string> Repositories { get; } = ["Abdullah-Dawoud/Agex", "Abdullah-Dawoud/Ai-COGY"];
        /// <summary>Package name prefixes that installs of the earlier product look for ("agex-&lt;version&gt;-&lt;rid&gt;").</summary>
        public static IReadOnlyList<string> AssetPrefixes { get; } = ["agex"];
        /// <summary>Product names written in install markers and shortcuts by earlier installers.</summary>
        public static IReadOnlyList<string> Products { get; } = ["AGEX", "Agex"];
        /// <summary>macOS bundle id of the shipped app. Kept so existing installs, permissions and login items stay attached to it.</summary>
        public const string MacBundleId = "com.agex.desktop";
        /// <summary>Repository secret and variable names used by the release workflow. Renaming them needs the owner to recreate the secret.</summary>
        public static IReadOnlyList<string> WorkflowSettings { get; } = ["AGEX_RELEASE_SIGNING_KEY", "AGEX_STABLE_RELEASE", "AGEX_REPOSITORY", "AGEX_HOME"];
    }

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
