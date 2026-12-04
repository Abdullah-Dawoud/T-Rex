using Trex.Core.Downloads;
using Trex.Core.Agents;
using Trex.Core.Platform;
using Trex.Core.Runtime;
using Trex.Core.Settings;
using Trex.Core.Teams;
using Trex.Core.Orchestration;
using Microsoft.Win32;

namespace Trex.Core.Connections;

public sealed record PortableProductionPackage(string Version, Uri Source, string Sha256, long Bytes, string Executable);
public sealed record ProductionTool(string Id, string Name, string Source, string License, string Purpose,
    string[] Commands, string Recipe, PortableProductionPackage? Portable = null);
public sealed record ProductionToolStatus(ProductionTool Tool, string? Executable, bool Managed)
{
    public bool PartialManagedInstallation { get; init; }
    public string? Source { get; init; }
}
public sealed record ProductionToolVerification(bool Succeeded, string Version, string Detail);
public sealed record ProductionToolAccess(ProductionToolStatus Installation, bool Authorized, bool Compatible,
    bool? Operational, RequirementState State, string Detail)
{
    public ProductionToolVerification? Verification { get; init; }
}

/// <summary>One profile-owned inventory and installer shared by teams and request dispatch.</summary>
public sealed class ProductionTools(IPlatformService platform, DownloadManager downloads, string? previousProfile = null)
{
    public static IReadOnlyList<ProductionTool> Catalog { get; } =
    [
        new("openscad", "OpenSCAD", "https://openscad.org/downloads.html", "GPL-2.0-or-later",
            "Parametric solids, mesh handoff and 2D profiles.", ["openscad.com", "openscad"],
            "Write editable .scad and export with -o part.stl part.scad or -o profile.svg profile.scad. Use millimetres; verify dimensions and mesh before Blender import.",
            new("2021.01", new("https://files.openscad.org/OpenSCAD-2021.01-x86-64.zip"),
                "fb0caabf5bbc89f8f2f80c10b79ae64d697aaff6efd58b2756f5d6270edb7ba7", 21884613, "openscad-2021.01/openscad.com")),
        new("blender", "Blender", "https://www.blender.org/download/", "GPL-3.0-or-later",
            "Editable scenes, materials, cameras, animation, rendering and mesh export.", ["blender"],
            "Use --background --factory-startup --disable-autoexec --python-exit-code 1 --python project_script.py. Keep the script and .blend; export GLB for exchange and render frames before encoding.",
            new("4.5.13", new("https://download.blender.org/release/Blender4.5/blender-4.5.13-windows-x64.zip"),
                "b5fdf800ce65fa2f209e8f68d02667e4d720fa1c42f247c72d1882ab04decba6", 398648740, "blender-4.5.13-windows-x64/blender.exe")),
        new("freecad", "FreeCAD", "https://www.freecad.org/downloads.php", "LGPL-2.0-or-later",
            "Parametric parts and STEP exchange.", ["FreeCADCmd", "FreeCADCmd.exe"],
            "Use FreeCADCmd with a project-owned Python macro. Use FreeCAD.newDocument(), Part, doc.recompute(), doc.saveAs() and Import.export() for STEP. Keep .FCStd and check solid validity.",
            new("1.1.4", new("https://github.com/FreeCAD/FreeCAD/releases/download/1.1.4/FreeCAD_1.1.4-Windows-x86_64-py311.7z"),
                "4828741fc91ee37fafcdb97a1abacb18b04ba451ac4372d9ff7a7349b36f4d6d", 418088341, "bin/FreeCADCmd.exe")),
        new("inkscape", "Inkscape", "https://inkscape.org/release/", "GPL-2.0-or-later",
            "Editable SVG design with PNG and PDF exports.", ["inkscape.com", "inkscape"],
            "Keep editable SVG and use design.svg --export-type=png --export-filename=design.png or --export-type=pdf for a print proof."),
        new("gimp", "GIMP", "https://www.gimp.org/downloads/", "GPL-3.0-or-later",
            "Raster editing, compositing and editable XCF projects.", ["gimp-console-3.0.exe", "gimp-3.0", "gimp"],
            "Use GIMP 3's noninteractive Python batch interpreter (verify --help and interpreter availability). Work on a copy, retain XCF layers, and export a separate PNG."),
        new("ffmpeg", "FFmpeg", "https://ffmpeg.org/download.html", "LGPL/GPL, depending on build",
            "Clip assembly, transitions, transcoding, audio and final delivery.", ["ffmpeg"],
            "Use -nostdin -n, explicit inputs and stream mapping, and verify final duration, dimensions and codecs with ffprobe. Never overwrite originals."),
    ];

    private readonly SemaphoreSlim _lifecycle = new(1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTimeOffset At, ProductionToolVerification Check)> _probes = new();
    private const string DecoderName = "7zr-26.05.exe";
    private const long DecoderBytes = 602624;
    private string Root => Path.Combine(platform.Paths.DataRoot, "runtimes", "production");
    private string RegistrationPath(string id) => Path.Combine(Root, id + ".location.json");
    private sealed record ToolLocation(string Executable);

    public static ProductionTool? FindDefinition(string id) => Catalog.FirstOrDefault(item => item.Id == id);

    public ProductionToolStatus Inspect(ProductionTool tool)
    {
        var managed = FindManaged(tool, Root);
        var partial = managed is null && IsCompatible(tool) && Directory.Exists(Path.Combine(Root, tool.Id));
        if (ReadRegistration(tool) is { } configured)
            return new(tool, configured, SamePath(managed, configured)) { Source = "Saved executable", PartialManagedInstallation = partial };
        if (managed is not null) return new(tool, managed, true) { Source = "T-Rex managed" };
        var executable = ToolLocator.Locate(platform, tool.Id, tool.Commands);
        var source = executable is null ? null : "PATH or tool override";
        if (executable is null && platform.Os == OsKind.Windows && OperatingSystem.IsWindows())
        {
            executable = FindRegisteredWindowsTool(tool);
            if (executable is not null) source = "Windows installation record";
        }
        if (platform.Os == OsKind.Windows && executable is null)
        {
            var files = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var candidates = tool.Id switch
            {
                "openscad" => new[] { Path.Combine(files, "OpenSCAD", "openscad.com") },
                "inkscape" => [Path.Combine(files, "Inkscape", "bin", "inkscape.com"), Path.Combine(files, "Inkscape", "bin", "inkscape.exe")],
                "gimp" => [Path.Combine(files, "GIMP 3", "bin", "gimp-console-3.0.exe")],
                "freecad" => FindVersioned(files, "FreeCAD*", "bin/FreeCADCmd.exe"),
                "blender" => FindVersioned(Path.Combine(files, "Blender Foundation"), "Blender*", "blender.exe")
                    .Concat(FindVersioned(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Programs", "Blender Foundation"), "Blender*", "blender.exe")).ToArray(),
                _ => [],
            };
            executable = candidates.FirstOrDefault(File.Exists);
            if (executable is not null) source = "System installation";
        }
        if (platform.Os == OsKind.MacOS && executable is null && tool.Id == "blender")
        {
            executable = platform.FindExecutable("/Applications/Blender.app/Contents/MacOS/Blender");
            if (executable is not null) source = "Applications folder";
        }
        if (executable is null && previousProfile is not null && !SamePath(platform.Paths.DataRoot, previousProfile))
        {
            executable = FindManaged(tool, Path.Combine(previousProfile, "runtimes", "production"));
            if (executable is not null) source = "Existing T-Rex installation";
        }
        return new(tool, executable, false) { PartialManagedInstallation = partial, Source = source };
    }

    private static bool SamePath(string? left, string right) =>
        string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private string? FindManaged(ProductionTool tool, string root)
    {
        if (platform.Os != OsKind.Windows) return null;
        var target = Path.Combine(root, tool.Id);
        var relative = tool.Portable is { } pin && IsCompatible(tool) ? new[] { pin.Executable }
            : tool.Id == "ffmpeg" ? [Path.Combine("bin", "ffmpeg.exe"), "ffmpeg.exe"] : [];
        var exact = relative.Select(path => Path.GetFullPath(Path.Combine(target, path))).FirstOrDefault(File.Exists);
        if (exact is not null || !IsCompatible(tool)) return exact;
        return tool.Id switch
        {
            "blender" => FindVersioned(target, "blender-*", "blender.exe").FirstOrDefault(File.Exists),
            "openscad" => FindVersioned(target, "openscad-*", "openscad.com").FirstOrDefault(File.Exists),
            "freecad" => FindVersioned(target, "FreeCAD*", "bin/FreeCADCmd.exe").FirstOrDefault(File.Exists),
            _ => null,
        };
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string? FindRegisteredWindowsTool(ProductionTool tool)
    {
        const string records = @"Software\Microsoft\Windows\CurrentVersion\App Paths\";
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        foreach (var name in tool.Commands.Select(command => Path.ChangeExtension(command, ".exe")).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                using var key = hive.OpenSubKey(records + name);
                if (key?.GetValue(null) is string value && value.Trim().Trim('"') is { } path
                    && Path.IsPathFullyQualified(path) && File.Exists(path)) return Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { }
        }
        return null;
    }

    private string? ReadRegistration(ProductionTool tool)
    {
        try
        {
            var record = RegistrationPath(tool.Id);
            if (!File.Exists(record)) return null;
            Memory.MemorySelectedFiles.DemandRegular(record);
            return Json.ReadFile<ToolLocation>(record) is { Executable: { } path } && Path.IsPathFullyQualified(path) && File.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException) { return null; }
    }

    public async Task<ProductionToolVerification> UseExistingAsync(string id, string executable, CancellationToken token)
    {
        var tool = FindDefinition(id) ?? throw new ArgumentException("Unknown production tool.", nameof(id));
        if (!Path.IsPathFullyQualified(executable)) throw new ArgumentException("Choose a full executable path.", nameof(executable));
        var path = Path.GetFullPath(executable);
        // Package managers such as winget put a link in a shared Links folder. Use the program the link points to.
        try { if (File.ResolveLinkTarget(path, returnFinalTarget: true) is { Exists: true } target) path = target.FullName; }
        catch (IOException) { }
        if (platform.Os == OsKind.Windows && !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            && !Path.GetExtension(path).Equals(".com", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose an EXE or COM application file.", nameof(executable));
        Memory.MemorySelectedFiles.DemandRegular(path);
        var check = await VerifyAsync(new(tool, path, false), token, refresh: true).ConfigureAwait(false);
        if (check.Succeeded)
        {
            token.ThrowIfCancellationRequested();
            var record = RegistrationPath(tool.Id);
            DownloadManager.EnsureSafePath(record);
            Json.WriteFile(record, new ToolLocation(path));
        }
        return check;
    }

    public bool IsCompatible(ProductionTool tool) =>
        tool.Portable is not null && platform.Os == OsKind.Windows && platform.Architecture == "x64";

    public static long DownloadBytes(PortableProductionPackage pin) =>
        pin.Bytes + (pin.Source.AbsolutePath.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) ? DecoderBytes : 0);

    public bool HasCachedRelease(ProductionTool tool)
    {
        if (!IsCompatible(tool) || tool.Portable is not { } pin) return false;
        var extension = pin.Source.AbsolutePath.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) ? ".7z" : ".zip";
        var archive = Path.Combine(CacheDirectory(Root, tool, pin), "release" + extension);
        return File.Exists(archive) || DownloadManager.HasPinnedPartial(archive, pin.Source, pin.Bytes);
    }

    public async Task<string> InstallAsync(string id, CancellationToken token, string? verifiedArchive = null)
    {
        var tool = FindDefinition(id) ?? throw new ArgumentException("Unknown production tool.", nameof(id));
        await _lifecycle.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var detected = Inspect(tool);
            if (detected.Executable is { } existing)
            {
                var check = await VerifyAsync(detected, token).ConfigureAwait(false);
                if (!check.Succeeded) throw new InstallFailedException(check.Detail + " Choose another installation or repair the detected copy.");
                return existing;
            }
            if (!IsCompatible(tool) || tool.Portable is not { } pin) throw new InstallFailedException("Use the official installer for this tool and platform.");
            var target = Path.Combine(Root, tool.Id);
            if (Directory.Exists(target)) throw new InstallFailedException("A partial installation exists. Remove it from Tools before retrying.");
            DownloadManager.EnsureSafePath(Root);
            Directory.CreateDirectory(Root);
            if (new DriveInfo(Path.GetPathRoot(Root)!).AvailableFreeSpace < pin.Bytes * 5)
                throw new InstallFailedException("Free more disk space before installing this tool.");
            var jobId = "production-" + tool.Id + "-" + Guid.NewGuid().ToString("N");
            var stage = Path.Combine(Root, jobId);
            var group = new DownloadGroup(jobId, tool.Name, "Production tool installation", true, DownloadBytes(pin), true);
            var job = downloads.RegisterExternalOperation(jobId, tool.Name, group.Purpose, tool.Name, pin.Source, tool.License, target, token, group);
            token = job.CancellationToken;
            try
            {
                var sevenZip = pin.Source.AbsolutePath.EndsWith(".7z", StringComparison.OrdinalIgnoreCase);
                var archiveName = sevenZip ? "release.7z" : "release.zip";
                var cache = CacheDirectory(Root, tool, pin);
                DownloadManager.EnsureSafePath(cache);
                Directory.CreateDirectory(cache);
                var archive = Path.Combine(cache, archiveName);
                await RestoreArchiveAsync(tool, pin, archive, stage, verifiedArchive, token).ConfigureAwait(false);
                await downloads.Start(new(jobId + "-archive", tool.Name + " portable release", "Verified archive", tool.Name,
                    pin.Source, tool.License, pin.Bytes, archive, pin.Sha256, group with { IsOwner = false }), token).Completion.ConfigureAwait(false);
                job.ReportProgress("Extracting verified release");
                var content = Path.Combine(stage, "content");
                if (sevenZip)
                {
                    var decoder = Path.Combine(cache, DecoderName);
                    if (verifiedArchive is not null && File.Exists(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(verifiedArchive))!, DecoderName)))
                        await PublishVerifiedCopyAsync(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(verifiedArchive))!, DecoderName),
                            decoder, stage, DecoderBytes, VerifiedArchive.ExtractorSha256, token).ConfigureAwait(false);
                    await downloads.Start(new(jobId + "-decoder", "7-Zip decoder", "Verified extraction helper", "7-Zip",
                        new Uri("https://github.com/ip7z/7zip/releases/download/26.05/7zr.exe"), "LGPL", DecoderBytes, decoder,
                        VerifiedArchive.ExtractorSha256, group with { IsOwner = false }), token).Completion.ConfigureAwait(false);
                    Directory.CreateDirectory(content);
                    await VerifiedArchive.ExtractVerifiedAsync(archive, content, token.ThrowIfCancellationRequested, token, decoder).ConfigureAwait(false);
                    if (!File.Exists(Path.Combine(content, pin.Executable)) && Directory.GetDirectories(content) is [var nested])
                        content = nested;
                }
                else await Task.Run(() => ArtifactDownloader.Extract(archive, content), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var stagedExecutable = Path.Combine(content, pin.Executable);
                if (!File.Exists(stagedExecutable)) throw new InstallFailedException("The reviewed executable is missing from the archive.");
                job.ReportVerification("Verifying executable");
                var check = await VerifyAsync(new(tool, stagedExecutable, true), token).ConfigureAwait(false);
                if (!check.Succeeded) throw new InstallFailedException(check.Detail);
                token.ThrowIfCancellationRequested();
                Directory.Move(content, target);
                var installed = Path.GetFullPath(Path.Combine(target, pin.Executable));
                _probes[ProbeKey(installed)] = (DateTimeOffset.UtcNow, check);
                job.Complete(installed: true);
                return installed;
            }
            catch (OperationCanceledException) { job.Cancelled(); throw; }
            catch (Exception ex) { job.Fail(Redactor.Redact(ex.Message)); throw; }
            finally
            {
                try { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        finally { _lifecycle.Release(); }
    }

    private static string CacheDirectory(string root, ProductionTool tool, PortableProductionPackage pin) =>
        Path.Combine(root, ".downloads", tool.Id, pin.Version);

    private async Task RestoreArchiveAsync(ProductionTool tool, PortableProductionPackage pin, string archive, string stage,
        string? verifiedArchive, CancellationToken token)
    {
        if (verifiedArchive is not null)
        {
            await PublishVerifiedCopyAsync(verifiedArchive, archive, stage, pin.Bytes, pin.Sha256, token).ConfigureAwait(false);
            return;
        }
        if (File.Exists(archive)) return;
        var name = Path.GetFileName(archive);
        if (previousProfile is not null && !SamePath(platform.Paths.DataRoot, previousProfile))
        {
            var previousRoot = Path.Combine(previousProfile, "runtimes", "production");
            if (await TryRestoreAsync(Path.Combine(CacheDirectory(previousRoot, tool, pin), name)).ConfigureAwait(false)) return;
        }
        // Older releases kept their archive beside each extraction attempt.
        var interrupted = new List<string>();
        foreach (var oldStage in Directory.EnumerateDirectories(Root, "production-" + tool.Id + "-*").Take(32))
        {
            var suffix = Path.GetFileName(oldStage).Split('-')[^1];
            if (!Guid.TryParseExact(suffix, "N", out _)) continue;
            var candidate = Path.Combine(oldStage, name);
            if (await TryRestoreAsync(candidate).ConfigureAwait(false)) return;
            interrupted.Add(candidate);
        }
        if (File.Exists(archive + ".partial")) return;
        foreach (var candidate in interrupted)
        {
            try
            {
                if (!DownloadManager.HasPinnedPartial(candidate, pin.Source, pin.Bytes)) continue;
                var partial = candidate + ".partial";
                var metadata = partial + ".json";
                Memory.MemorySelectedFiles.DemandRegular(partial);
                Memory.MemorySelectedFiles.DemandRegular(metadata);
                Directory.CreateDirectory(stage);
                var pending = Path.Combine(stage, name + ".partial");
                await using (var input = new FileStream(partial, FileMode.Open, FileAccess.Read, FileShare.Read))
                await using (var output = File.Create(pending))
                    await input.CopyToAsync(output, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                File.Copy(metadata, archive + ".partial.json", overwrite: false);
                File.Move(pending, archive + ".partial");
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }

        async Task<bool> TryRestoreAsync(string candidate)
        {
            try
            {
                if (!File.Exists(candidate) || new FileInfo(candidate).Length != pin.Bytes) return false;
                await PublishVerifiedCopyAsync(candidate, archive, stage, pin.Bytes, pin.Sha256, token).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InstallFailedException) { return false; }
        }
    }

    private static async Task PublishVerifiedCopyAsync(string source, string destination, string stage,
        long bytes, string sha256, CancellationToken token)
    {
        var temporary = Path.Combine(stage, Path.GetFileName(destination));
        await StageVerifiedCopyAsync(source, temporary, bytes, sha256, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (File.Exists(destination)) Memory.MemorySelectedFiles.DemandRegular(destination);
        File.Move(temporary, destination, overwrite: true);
    }

    private static async Task StageVerifiedCopyAsync(string source, string destination, long bytes, string sha256, CancellationToken token)
    {
        Memory.MemorySelectedFiles.DemandRegular(source);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await using (var input = File.OpenRead(source))
        {
            if (input.Length != bytes) throw new InstallFailedException("The local archive size does not match the pinned release.");
            await using var output = File.Create(destination);
            await input.CopyToAsync(output, token).ConfigureAwait(false);
        }
        if (!string.Equals(await Updates.UpdateService.HashFileAsync(destination, token).ConfigureAwait(false), sha256, StringComparison.OrdinalIgnoreCase))
            throw new InstallFailedException("The local archive checksum does not match the pinned release.");
    }

    public async Task RemoveAsync(string id, CancellationToken token)
    {
        var tool = FindDefinition(id) ?? throw new ArgumentException("Unknown production tool.", nameof(id));
        if (!IsCompatible(tool)) throw new InstallFailedException("There is no T-Rex-managed installation for this tool.");
        await _lifecycle.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var target = Path.Combine(Root, tool.Id);
            if (!Directory.Exists(target)) return;
            Memory.MemorySelectedFiles.DemandRegular(target);
            await Task.Run(() => Directory.Delete(target, recursive: true), token).ConfigureAwait(false);
        }
        finally { _lifecycle.Release(); }
    }

    public string AgentContext(ProjectProfile project, JobTeam? team) =>
        DescribeAgentTools(AgentTools(project));

    public ProductionToolAccess Resolve(ProductionTool tool, ProjectProfile? profile, PermissionSettings permissions,
        IReadOnlyList<TeamMember> members, bool safeMode = false, bool commandsAllowed = true, bool fullAccess = false)
    {
        var install = Inspect(tool);
        var compatible = members.Any(CanRun);
        // Full Access grants the production tools without the Run commands, file and project-write switches. Safe Mode and a read-only workspace still apply.
        var permitted = !safeMode && profile?.AllowWrites != false
            && (fullAccess || commandsAllowed && permissions.RunCommands && permissions.ReadFiles && permissions.WriteProject);
        // One policy for every standard program: a trusted folder or the user's Full Access covers them all, so no per-program box is needed.
        var authorized = permitted && (FullAccessPolicy.For(fullAccess).Allows(AccessEffect.ProductionRuntimes) || profile?.Trusted == true || profile?.ProductionToolGrants.Contains(tool.Id) == true);
        var verification = LastVerification(install);
        bool? operational = verification?.Succeeded;
        var state = install.Executable is null ? RequirementState.NotInstalled
            : !authorized ? RequirementState.NeedsPermission
            : !compatible ? RequirementState.NeedsDependency
            : operational != true ? RequirementState.NeedsCheck : RequirementState.Ready;
        var detail = state switch
        {
            RequirementState.NotInstalled when install.PartialManagedInstallation => "Managed installation is incomplete. Remove its files before retrying.",
            RequirementState.NotInstalled => "Executable not detected. Install or repair this runtime.",
            RequirementState.NeedsPermission when !permitted => "Agent use is blocked by: " + string.Join(", ", new[] {
                safeMode ? "Safe Mode" : "", !commandsAllowed ? "command approval policy" : "",
                !permissions.RunCommands ? "command permission" : "", !permissions.ReadFiles ? "file-read permission" : "",
                !permissions.WriteProject ? "project-write permission" : "", profile?.AllowWrites == false ? "workspace is read-only" : ""
            }.Where(reason => reason.Length > 0)) + ".",
            RequirementState.NeedsPermission => "Installed. Enable for this workspace or allow it when submitting the request.",
            RequirementState.NeedsDependency => "Allowed. Select an agent with file and command access and a valid model.",
            RequirementState.NeedsCheck when operational == false => verification!.Detail,
            RequirementState.NeedsCheck => "Allowed. T-Rex checks the executable before use.",
            _ => "Executable verified. Allowed for this workspace and available to a compatible agent.",
        };
        return new(install, authorized, compatible, operational, state, detail) { Verification = verification };
    }

    public static bool CanRun(TeamMember member) => member.CanReadFiles && member.CanWrite
        && member.ModelConfigurationProblem.Length == 0 && member.Adapter.Capabilities.Contains(Capability.RunCommands);

    public async Task<bool> ProbeAsync(ProductionToolStatus installation, CancellationToken token) =>
        (await VerifyAsync(installation, token).ConfigureAwait(false)).Succeeded;

    public ProductionToolVerification? LastVerification(ProductionToolStatus installation) =>
        installation.Executable is { } path && _probes.TryGetValue(ProbeKey(path), out var evidence)
        && DateTimeOffset.UtcNow - evidence.At < ProbeLifetime(evidence.Check.Succeeded) ? evidence.Check : null;

    public async Task<ProductionToolVerification> VerifyAsync(ProductionToolStatus installation, CancellationToken token, bool refresh = false)
    {
        token.ThrowIfCancellationRequested();
        if (installation.Executable is not { } path || !File.Exists(path)) return new(false, "", "Executable no longer detected. Refresh local status.");
        var key = ProbeKey(path);
        if (!refresh && LastVerification(installation) is { } cached) return cached;
        var result = await new ProcessRunner(platform).RunAsync(new()
        {
            FileName = path, Arguments = installation.Tool.Id switch
            {
                "blender" => ["--background", "--factory-startup", "--disable-autoexec", "--python-exit-code", "1",
                    "--python-expr", "import bpy; print('T-Rex Blender ' + bpy.app.version_string)"],
                "ffmpeg" => ["-version"],
                _ => ["--version"],
            },
            WorkingDirectory = Path.GetDirectoryName(path)!, Timeout = TimeSpan.FromSeconds(12), MaxCaptureChars = 8192,
            Label = installation.Tool.Name + " executable check",
        }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var marker = installation.Tool.Id == "blender" ? "T-Rex Blender " : installation.Tool.Name;
        var version = (result.Stdout + "\n" + result.Stderr).Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(line => line.StartsWith(marker, StringComparison.OrdinalIgnoreCase));
        if (version is not null && installation.Tool.Id == "blender") version = version["T-Rex ".Length..];
        if (version is not null) version = Redactor.Redact(version[..Math.Min(version.Length, 100)]);
        var detail = result.Outcome switch
        {
            ProcessOutcome.Ok when version is not null => "Executable check passed · " + version,
            ProcessOutcome.Ok => "The executable did not report the expected version.",
            ProcessOutcome.TimedOut => "The executable check timed out. Close any setup prompts and retry.",
            ProcessOutcome.StartFailed => "The executable could not start. " + Redactor.Redact(result.ErrorMessage),
            ProcessOutcome.ExitNonZero => $"The executable check exited with code {result.ExitCode}. Open the application to check its setup.",
            _ => "The executable check did not complete. Retry after checking the installation.",
        };
        var check = new ProductionToolVerification(result.Succeeded && version is not null, version ?? "", detail);
        if (_probes.Count > 128) _probes.Clear();
        _probes[key] = (DateTimeOffset.UtcNow, check);
        return check;
    }

    private static TimeSpan ProbeLifetime(bool ok) => ok ? TimeSpan.FromMinutes(30) : TimeSpan.FromSeconds(20);
    private static string ProbeKey(string path)
    {
        try { var file = new FileInfo(path); return $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return path; }
    }

    public static IReadOnlyList<ProductionTool> RequiredFor(JobTeam? team, string request)
    {
        var programs = team?.Requirements.Where(item => item.Kind == RequirementKind.Program).ToArray() ?? [];
        var required = programs.Where(item => item.Level == RequirementLevel.Required).Select(item => FindDefinition(item.Id))
            .Concat(NativeOutputs(request).Select(ForOutput)).OfType<ProductionTool>().ToList();
        required.AddRange(Catalog.Where(tool => ExplicitlyRequests(request, tool)));
        if (RequestsBlender(request)) required.Add(FindDefinition("blender")!);
        // Production teams nominate their primary runtime for a build. Secondary tools
        // remain optional unless the request explicitly names their output format.
        if ((team is { OriginId.Length: > 0 } ? team.OriginId : team?.Id) is "modeling-animation" or "architecture-visualization" or "engineering-cad" or "ai-video-production" or "graphic-design-photo"
            && programs.FirstOrDefault(item => item.Level != RequirementLevel.Optional) is { } primary
            && FindDefinition(primary.Id) is { } tool) required.Add(tool);
        return required.DistinctBy(tool => tool.Id).ToArray();
    }

    internal static bool ExplicitlyRequests(string request, ProductionTool tool) =>
        System.Text.RegularExpressions.Regex.IsMatch(request,
            @"\b(?:use|using|with|run|through|in)\s+(?:the\s+)?(?:managed\s+)?"
            + System.Text.RegularExpressions.Regex.Escape(tool.Name) + @"\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));

    internal static bool RequestsBlender(string request) => ExplicitlyRequests(request, FindDefinition("blender")!)
        || NativeOutputs(request).Any(path => path.Equals(".blend", StringComparison.OrdinalIgnoreCase))
        || RequestsNewScene(request);

    internal static bool RequestsNewScene(string request) => System.Text.RegularExpressions.Regex.IsMatch(request,
            @"\b(?:make|create|build|generate|design|model|animate|render)\b[^.!?\r\n]{0,140}\b(?:Blender\s+(?:scene|model|animation)|3D\s+(?:scene|model|animation|render))\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));

    internal IReadOnlyList<ProductionToolStatus> AgentTools(ProjectProfile project)
    {
        return Catalog.Where(tool => project.ProductionToolGrants.Contains(tool.Id))
            .Select(Inspect).ToArray();
    }

    internal static string DescribeAgentTools(IReadOnlyList<ProductionToolStatus> tools)
    {
        var allowed = tools.Where(status => status.Executable is not null).ToArray();
        if (allowed.Length == 0) return "";
        return "PROJECT PRODUCTION TOOLS (local commands, subject to the current command and write approvals). "
            + "Use project-owned inputs and outputs, preserve source files, and record executable, parameters and verified outputs at each handoff.\n"
            + string.Join("\n", allowed.Select(status => $"{status.Tool.Name}: executable {System.Text.Json.JsonSerializer.Serialize(status.Executable)}. {status.Tool.Recipe}"));
    }

    internal static IEnumerable<string> NativeOutputs(string request) =>
        System.Text.RegularExpressions.Regex.Matches(request, @"\.(?:blend|fcstd|xcf)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)).Select(match => match.Value);

    internal static ProductionTool? ForOutput(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".blend" => FindDefinition("blender"),
        ".fcstd" => FindDefinition("freecad"),
        ".xcf" => FindDefinition("gimp"),
        _ => null,
    };

    internal static bool HasBlenderHeader(string path)
    {
        try
        {
            Trex.Core.Memory.MemorySelectedFiles.DemandRegular(path);
            using var input = File.OpenRead(path);
            Span<byte> header = stackalloc byte[7];
            return input.Length > 12 && input.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
                && header.SequenceEqual("BLENDER"u8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private static string[] FindVersioned(string root, string pattern, string executable)
    {
        try { return Directory.Exists(root) ? Directory.GetDirectories(root, pattern).OrderDescending(StringComparer.OrdinalIgnoreCase)
            .Select(directory => Path.Combine(directory, executable)).ToArray() : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
