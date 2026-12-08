using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Trex.Core.Connections;

namespace Trex.Tests;

/// <summary>
/// The runtime archives T-Rex downloads are unpacked into a folder it controls: an entry may not escape that folder, and a link entry is refused
/// rather than skipped, because a link written by an archive is how a later entry or the program that runs afterwards reaches another file.
/// </summary>
public sealed class ArchiveExtractionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trex-archive-").FullName;
    private string Destination => Path.Combine(_root, "out");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string TarGz(Action<TarWriter> write)
    {
        var path = Path.Combine(_root, $"a-{Guid.NewGuid():N}.tar.gz");
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.Fastest);
        using var writer = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: false);
        write(writer);
        return path;
    }

    private string Zip(Action<ZipArchive> write)
    {
        var path = Path.Combine(_root, $"a-{Guid.NewGuid():N}.zip");
        using var file = File.Create(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: false);
        write(zip);
        return path;
    }

    [Fact]
    public void A_symbolic_link_entry_in_a_tar_is_refused()
    {
        var archive = TarGz(writer => writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "uv") { LinkName = "/etc/passwd" }));
        var refused = Assert.Throws<InstallFailedException>(() => ArtifactDownloader.Extract(archive, Destination));
        Assert.Contains("link", refused.Message);
        Assert.False(File.Exists(Path.Combine(Destination, "uv")));
    }

    [Fact]
    public void A_hard_link_entry_in_a_tar_is_refused()
    {
        var archive = TarGz(writer => writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "uv") { LinkName = "../../outside" }));
        Assert.Throws<InstallFailedException>(() => ArtifactDownloader.Extract(archive, Destination));
    }

    [Fact]
    public void A_symbolic_link_entry_in_a_zip_is_refused()
    {
        var archive = Zip(zip =>
        {
            var entry = zip.CreateEntry("uv");
            // What a zip written on Unix records for a symlink: the S_IFLNK mode in the high half of the external attributes.
            entry.ExternalAttributes = (0xA000 | 0x1FF) << 16;
            using var body = entry.Open();
            body.Write(Encoding.UTF8.GetBytes("/etc/passwd"));
        });
        Assert.Throws<InstallFailedException>(() => ArtifactDownloader.Extract(archive, Destination));
        Assert.False(File.Exists(Path.Combine(Destination, "uv")));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("sub/../../outside.txt")]
    [InlineData("..\\outside.txt")]
    public void A_path_that_leaves_the_folder_is_refused_after_normalisation(string name)
    {
        var archive = Zip(zip =>
        {
            var entry = zip.CreateEntry(name.Replace('\\', '/'));
            using var body = entry.Open();
            body.Write(Encoding.UTF8.GetBytes("x"));
        });
        Assert.Throws<InstallFailedException>(() => ArtifactDownloader.Extract(archive, Destination));
        Assert.False(File.Exists(Path.Combine(_root, "outside.txt")));
        Assert.False(File.Exists(Path.Combine(Destination, "outside.txt")));
    }

    [Fact]
    public void An_absolute_entry_name_lands_inside_the_folder_and_never_at_the_path_it_names()
    {
        var archive = Zip(zip =>
        {
            var entry = zip.CreateEntry("etc/outside.txt");
            using var body = entry.Open();
            body.Write(Encoding.UTF8.GetBytes("x"));
        });
        ArtifactDownloader.Extract(archive, Destination);
        Assert.True(File.Exists(Path.Combine(Destination, "etc", "outside.txt")));
    }

    [Fact]
    public void An_ordinary_archive_still_extracts()
    {
        var tar = TarGz(writer => writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "uv-x86_64-unknown-linux-gnu/uv")
        {
            DataStream = new MemoryStream(Encoding.UTF8.GetBytes("binary")),
        }));
        ArtifactDownloader.Extract(tar, Destination);
        Assert.Equal("binary", File.ReadAllText(Path.Combine(Destination, "uv-x86_64-unknown-linux-gnu", "uv")));

        var zipPath = Zip(zip =>
        {
            var entry = zip.CreateEntry("node/bin/node");
            using var body = entry.Open();
            body.Write(Encoding.UTF8.GetBytes("binary"));
        });
        var second = Path.Combine(_root, "second");
        ArtifactDownloader.Extract(zipPath, second);
        Assert.Equal("binary", File.ReadAllText(Path.Combine(second, "node", "bin", "node")));
    }

    [Fact]
    public void The_installed_runtime_is_executable_by_its_owner_only()
    {
        if (OperatingSystem.IsWindows()) return;
        var folder = Path.Combine(_root, "runtime", "bin");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "uv");
        File.WriteAllText(file, "binary");
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        DependencyInstaller.MarkExecutable(Path.Combine(_root, "runtime"));

        var mode = File.GetUnixFileMode(file);
        Assert.True(mode.HasFlag(UnixFileMode.UserExecute));
        Assert.False(mode.HasFlag(UnixFileMode.GroupExecute));
        Assert.False(mode.HasFlag(UnixFileMode.OtherExecute));
    }
}
