using System.Diagnostics;
using Trex.Core.Orchestration;
using Trex.Core.Settings;

namespace Trex.Tests;

/// <summary>
/// Work order item 30: an outside read follows no link. A link (symbolic link or junction) into a protected location is protected, a link
/// below an allowed folder is refused, and a normal file still copies. Directory links use a junction on Windows (no privilege needed) and a
/// symbolic link elsewhere; file links need a symbolic link, which Windows allows only with Developer Mode or elevation.
/// </summary>
public sealed class OutsideReadLinkTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trex-links-").FullName;
    private string Data => Path.Combine(_root, "data");
    private string Allowed => Path.Combine(_root, "allowed");
    private string Secret => Path.Combine(Data, "secure", "token.txt");

    public OutsideReadLinkTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Secret)!);
        File.WriteAllText(Secret, "placeholder-not-a-real-token");
        Directory.CreateDirectory(Allowed);
        File.WriteAllText(Path.Combine(Allowed, "notes.txt"), "normal file");
        Directory.CreateDirectory(Path.Combine(_root, "elsewhere"));
        File.WriteAllText(Path.Combine(_root, "elsewhere", "other.txt"), "outside the allowed folder");
    }

    public void Dispose()
    {
        // Remove links first so a recursive delete never walks through one.
        foreach (var entry in Directory.EnumerateFileSystemEntries(Allowed))
        {
            FileSystemInfo info = Directory.Exists(entry) ? new DirectoryInfo(entry) : new FileInfo(entry);
            if (info.LinkTarget is not null) info.Delete();
        }
        // The copies are read-only by design.
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    private PermissionSettings InFolder => new() { ReadOutsideProject = true, OutsideFolders = [Allowed] };
    private static PermissionSettings WholeComputer => new() { ReadOutsideProject = true, ReadWholeComputer = true };

    private OutsideReadDecision Decide(string path, PermissionSettings permissions) => OutsideReadPolicy.Decide(path, permissions, fullAccess: false, [], Data);

    internal static void LinkDirectory(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            process.WaitForExit(30_000);
        }
        else Directory.CreateSymbolicLink(link, target);
        Assert.True(Directory.Exists(link) && new DirectoryInfo(link).LinkTarget is not null, "The test could not create a directory link.");
    }

    private static bool CanLinkFiles()
    {
        var folder = Directory.CreateTempSubdirectory("trex-link-probe-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "a"), "");
            File.CreateSymbolicLink(Path.Combine(folder, "b"), Path.Combine(folder, "a"));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        finally { Directory.Delete(folder, recursive: true); }
    }

    public sealed class FileLinkFactAttribute : FactAttribute
    {
        public FileLinkFactAttribute() { if (!CanLinkFiles()) Skip = "This account cannot create symbolic links (Windows needs Developer Mode or elevation)."; }
    }

    [FileLinkFact]
    public void A_file_that_is_a_link_to_a_protected_file_is_protected_in_every_mode()
    {
        var link = Path.Combine(Allowed, "innocent.txt");
        File.CreateSymbolicLink(link, Secret);
        Assert.Equal(OutsideReadDecision.Protected, Decide(link, InFolder));
        Assert.Equal(OutsideReadDecision.Protected, Decide(link, WholeComputer));
        long total = 0;
        Assert.Empty(OutsideReadPolicy.CopyReadOnly(link, Path.Combine(_root, "staging"), Data, ref total));
    }

    [FileLinkFact]
    public void A_file_link_below_an_allowed_folder_is_not_followed()
    {
        var link = Path.Combine(Allowed, "other.txt");
        File.CreateSymbolicLink(link, Path.Combine(_root, "elsewhere", "other.txt"));
        Assert.Equal(OutsideReadDecision.Linked, Decide(link, InFolder));
    }

    [Fact]
    public void A_linked_folder_below_an_allowed_folder_is_refused()
    {
        LinkDirectory(Path.Combine(Allowed, "linked"), Path.Combine(_root, "elsewhere"));
        var file = Path.Combine(Allowed, "linked", "other.txt");
        Assert.True(File.Exists(file));
        Assert.Equal(OutsideReadDecision.Linked, Decide(file, InFolder));
        Assert.Equal(OutsideReadDecision.Linked, Decide(Path.Combine(Allowed, "linked"), InFolder));
    }

    [Fact]
    public void A_linked_folder_that_leads_into_a_protected_location_is_protected_in_every_mode()
    {
        LinkDirectory(Path.Combine(Allowed, "keys"), Path.GetDirectoryName(Secret)!);
        var file = Path.Combine(Allowed, "keys", "token.txt");
        Assert.True(File.Exists(file));
        Assert.Equal(OutsideReadDecision.Protected, Decide(file, InFolder));
        Assert.Equal(OutsideReadDecision.Protected, Decide(file, WholeComputer));
        // An allowed folder that is itself a link into a protected location copies nothing from it.
        Assert.Equal(OutsideReadDecision.Protected, Decide(Path.Combine(Allowed, "keys"), new PermissionSettings { ReadOutsideProject = true, OutsideFolders = [Path.Combine(Allowed, "keys")] }));
        long total = 0;
        Assert.Empty(OutsideReadPolicy.CopyReadOnly(Path.Combine(Allowed, "keys"), Path.Combine(_root, "staging"), Data, ref total));
    }

    [Fact]
    public void A_folder_copy_skips_a_link_inside_it_and_copies_the_normal_files()
    {
        LinkDirectory(Path.Combine(Allowed, "keys"), Path.GetDirectoryName(Secret)!);
        long total = 0;
        var copies = OutsideReadPolicy.CopyReadOnly(Allowed, Path.Combine(_root, "staging"), Data, ref total);
        var copy = Assert.Single(copies);
        Assert.Equal("notes.txt", Path.GetFileName(copy.Original));
    }

    [Fact]
    public void A_normal_file_in_an_allowed_folder_still_copies()
    {
        var file = Path.Combine(Allowed, "notes.txt");
        Assert.Equal(OutsideReadDecision.Allowed, Decide(file, InFolder));
        Assert.Null(OutsideReadPolicy.LinkBelow(Allowed, file));
        long total = 0;
        var copy = Assert.Single(OutsideReadPolicy.CopyReadOnly(file, Path.Combine(_root, "staging"), Data, ref total));
        Assert.Equal("normal file", File.ReadAllText(copy.Copy));
    }

    // ---------------------------------------------------------------- item 31: the agents' own sign-in files

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static TheoryData<string[]> SignInFiles => new()
    {
        new[] { ".claude", ".credentials.json" }, new[] { ".gemini", "oauth_creds.json" }, new[] { ".codex", "auth.json" },
        new[] { ".codex" }, new[] { ".config", "opencode", "opencode.json" }, new[] { ".local", "share", "opencode", "auth.json" },
    };

    [Theory]
    [MemberData(nameof(SignInFiles))]
    public void The_sign_in_files_of_the_agent_clis_are_protected_with_Read_whole_computer_on(string[] parts)
    {
        // Decided by path only: nothing is read or copied.
        Assert.Equal(OutsideReadDecision.Protected, Decide(Path.Combine([Home, .. parts]), WholeComputer));
    }

    [Theory]
    [InlineData(".claude", "settings.json")]
    [InlineData(".gemini", "settings.json")]
    [InlineData(".codex-notes", "readme.txt")]
    [InlineData(".config", "opencode-notes.txt")]
    public void A_neighbouring_file_is_still_allowed(string folder, string file)
    {
        Assert.Equal(OutsideReadDecision.Allowed, Decide(Path.Combine(Home, folder, file), WholeComputer));
    }
}
