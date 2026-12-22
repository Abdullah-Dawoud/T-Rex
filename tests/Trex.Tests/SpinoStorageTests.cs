using Trex.Core.Platform;
using Trex.Core.Spino;
using Trex.Core.Updates;

namespace Trex.Tests;

public sealed class SpinoStorageTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "trex-spino-storage-" + Guid.NewGuid().ToString("N"));
    public SpinoStorageTests() => Directory.CreateDirectory(_folder);
    public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }

    [Fact]
    public async Task A_chat_open_twice_keeps_every_message()
    {
        var chat = SpinoChats.NewId();
        var one = new SpinoHistory(_folder, chat);
        var two = new SpinoHistory(_folder, chat);
        var chats = new SpinoChats(_folder);
        one.Add(new(DateTimeOffset.Now, true, "first"));
        using var reading = new FileStream(one.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await Task.WhenAll(Enumerable.Range(0, 60).Select(i => Task.Run(() =>
        {
            (i % 2 == 0 ? one : two).Add(new(DateTimeOffset.Now, i % 2 == 0, "message " + i));
            if (i % 5 == 0) Assert.Single(chats.List());
        })));
        Assert.Equal(61, two.Load().Count);
    }

    [Fact]
    public void The_earlier_data_folder_moves_once_and_never_over_newer_data()
    {
        string? Environment(string name) => name switch { "APPDATA" or "XDG_DATA_HOME" => _folder, "HOME" => _folder, _ => null };
        var windows = OperatingSystem.IsWindows();
        var earlier = Path.Combine(_folder, windows ? "Turbino" : "turbino", windows ? "Spino" : "spino");
        Directory.CreateDirectory(Path.Combine(earlier, "chats"));
        File.WriteAllText(Path.Combine(earlier, "contacts.json"), "mine");

        Assert.True(SpinoData.MoveEarlierFolder(Environment));
        var current = SpinoData.DefaultFolder(Environment);
        Assert.Equal("mine", File.ReadAllText(Path.Combine(current, "contacts.json")));
        Assert.False(Directory.Exists(Path.GetDirectoryName(earlier)));

        Directory.CreateDirectory(earlier);
        File.WriteAllText(Path.Combine(earlier, "contacts.json"), "old");
        Assert.False(SpinoData.MoveEarlierFolder(Environment));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(current, "contacts.json")));
    }

    [Fact]
    public void Installed_update_downloads_are_removed_and_a_newer_one_stays()
    {
        var paths = new AppPaths(_folder, _folder, _folder);
        foreach (var name in new[] { "2.7.0", "2.10.0", "3.1.0", "notes" }) Directory.CreateDirectory(Path.Combine(paths.Updates, name));
        UpdateHandoff.CleanDownloads(paths, "2.10.0");
        Assert.Equal(["3.1.0", "notes"], Directory.GetDirectories(paths.Updates).Select(Path.GetFileName).Order());
    }
}
