namespace Trex.Core.Platform;

/// <summary>Environments for child processes that must not inherit the user's secrets.</summary>
public static class ChildEnvironments
{
    /// <summary>System locations only. No tokens, keys or other user variables.</summary>
    /// <remarks>The .NET install location is included: a .NET program cannot start without it when .NET is not in its default folder.</remarks>
    private static readonly string[] System = ["PATH", "PATHEXT", "SystemRoot", "SystemDrive", "WINDIR", "TEMP", "TMP", "TMPDIR", "LANG", "LC_ALL",
        "DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64"];

    /// <summary>Profile folders. Paths, not secrets; Node and Python tools fail to start without a home folder.</summary>
    private static readonly string[] Profile = ["HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA"];

    /// <summary>Operating-system locations a Windows or POSIX program needs to start. Paths and counts, never secrets.</summary>
    private static readonly string[] Runtime = ["ComSpec", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "ProgramData", "PROCESSOR_ARCHITECTURE",
        "NUMBER_OF_PROCESSORS", "PROCESSOR_IDENTIFIER", "PROCESSOR_LEVEL", "PROCESSOR_REVISION", "OS", "USERNAME", "USER", "SHELL", "TERM",
        "PSModulePath", "ALLUSERSPROFILE", "CommonProgramFiles", "CommonProgramFiles(x86)", "CommonProgramW6432", "PUBLIC", "HOMEDRIVE", "HOMEPATH",
        "COMPUTERNAME", "USERDOMAIN", "DriverData"];

    /// <summary>
    /// The environment of a program that supplies none of its own (version checks, tool probes, installers): the allowlist,
    /// the profile folders and the operating-system locations. User tokens and keys are never inherited by default.
    /// </summary>
    public static IDictionary<string, string?> Default(IPlatformService platform) => Pick(platform.ChildEnvironment(), [.. System, .. Profile, .. Runtime]);

    /// <summary>The allowlisted variables for a script run by a workspace tool.</summary>
    public static IDictionary<string, string?> Minimal(IPlatformService platform) => Pick(platform.ChildEnvironment(), System);

    /// <summary>
    /// Usage-reporting switches every MCP server gets, set after its own settings so none can turn them back on.
    /// Windows-MCP (and other tools built on the same libraries) report anonymous usage unless ANONYMIZED_TELEMETRY is false;
    /// DO_NOT_TRACK=1 is the common opt-out many other command-line tools honour.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> TelemetryOptOut = new Dictionary<string, string>
    {
        ["ANONYMIZED_TELEMETRY"] = "false",
        ["DO_NOT_TRACK"] = "1",
    };

    /// <summary>
    /// The environment of an MCP server: the allowlist, the profile folders, only the variables the server
    /// declares in <paramref name="secrets"/> (its configured <c>SecretEnvironment</c>), and the telemetry opt-outs.
    /// </summary>
    public static IDictionary<string, string?> ForMcpServer(IPlatformService platform, IReadOnlyDictionary<string, string> secrets)
    {
        var environment = Pick(platform.ChildEnvironment(), [.. System, .. Profile]);
        foreach (var (name, value) in secrets) environment[name] = value;
        foreach (var (name, value) in TelemetryOptOut) environment[name] = value;
        return environment;
    }

    private static Dictionary<string, string?> Pick(IDictionary<string, string?> source, IEnumerable<string> keys)
    {
        var clean = new Dictionary<string, string?>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var key in keys)
            if (source.TryGetValue(key, out var value)) clean[key] = value;
        return clean;
    }
}
