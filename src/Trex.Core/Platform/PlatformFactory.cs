namespace Trex.Core.Platform;

public static class PlatformFactory
{
    /// <summary>
    /// Creates the service for the running operating system. <c>TREX_HOME</c>
    /// (or <paramref name="homeOverride"/>) puts all data, logs and cache in one
    /// isolated folder, which tests and portable installs use. On macOS a profile
    /// that keeps its data elsewhere also gets a keychain service of its own, since
    /// the keychain itself is one store for the whole login.
    /// </summary>
    public static IPlatformService Create(string? homeOverride = null)
    {
        var paths = ResolvePaths(homeOverride ?? ProfileHome);
        // One place decides how the profile folders are created: owner-only, whatever the umask says.
        OwnerOnly.PrepareProfile(paths);
        if (OperatingSystem.IsWindows()) return new WindowsPlatformService(paths);
        if (OperatingSystem.IsMacOS()) return new MacPlatformService(paths);
        if (OperatingSystem.IsLinux()) return new LinuxPlatformService(paths);
        throw new PlatformNotSupportedException("T-Rex supports Windows, macOS and Linux.");
    }

    /// <summary>
    /// The macOS profile folder when nothing overrides it: the one profile that keeps the plain keychain service name every release has
    /// used, so the secrets its users already stored still read. See <c>MacPlatformService.KeychainServiceName</c>.
    /// </summary>
    internal static string DefaultMacDataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "Trex");

    /// <summary>Explicit T-Rex profile, with the legacy variable retained for compatibility.</summary>
    public static string? ProfileHome => Environment.GetEnvironmentVariable("TREX_HOME") is { Length: > 0 } trex
        ? trex : Environment.GetEnvironmentVariable("TIREX_HOME") is { Length: > 0 } home ? home : Environment.GetEnvironmentVariable("AGEX_HOME");

    public static AppPaths ResolvePaths(string? home)
    {
        if (!string.IsNullOrWhiteSpace(home))
        {
            var root = Path.GetFullPath(home);
            return new AppPaths(root, Path.Combine(root, "logs"), Path.Combine(root, "cache"));
        }
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var root = Path.Combine(local, "Trex");
            return new AppPaths(root, Path.Combine(root, "logs"), Path.Combine(root, "cache"));
        }
        if (OperatingSystem.IsMacOS())
        {
            var library = Path.Combine(user, "Library");
            return new AppPaths(DefaultMacDataRoot, Path.Combine(library, "Logs", "Trex"), Path.Combine(library, "Caches", "Trex"));
        }
        static string Xdg(string variable, string fallback) =>
            Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value && Path.IsPathRooted(value) ? value : fallback;
        return new AppPaths(
            Path.Combine(Xdg("XDG_DATA_HOME", Path.Combine(user, ".local", "share")), "trex"),
            Path.Combine(Xdg("XDG_STATE_HOME", Path.Combine(user, ".local", "state")), "trex", "logs"),
            Path.Combine(Xdg("XDG_CACHE_HOME", Path.Combine(user, ".cache")), "trex"));
    }
}
