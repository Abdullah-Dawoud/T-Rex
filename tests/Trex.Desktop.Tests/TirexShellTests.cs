using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;
using Avalonia.Platform;
using System.Diagnostics;

namespace Trex.Desktop.Tests;

public sealed class TirexShellTests
{
    [AvaloniaFact]
    public void Tirex_logo_derivatives_are_embedded_and_product_metadata_is_branded()
    {
        foreach (var size in new[] { 16, 24, 32, 48, 64, 128, 256, 512 })
        {
            using var stream = AssetLoader.Open(new Uri($"avares://T-Rex/Assets/trex-{size}.png"));
            using var bitmap = new Avalonia.Media.Imaging.Bitmap(stream);
            Assert.Equal(size, bitmap.PixelSize.Width); Assert.Equal(size, bitmap.PixelSize.Height);
        }
        using var icon = AssetLoader.Open(new Uri("avares://T-Rex/Assets/trex.ico"));
        using var reader = new BinaryReader(icon);
        Assert.Equal(0, reader.ReadUInt16()); Assert.Equal(1, reader.ReadUInt16()); Assert.Equal(7, reader.ReadUInt16());
        Assert.Equal("T-Rex", FileVersionInfo.GetVersionInfo(typeof(MainWindow).Assembly.Location).ProductName);
        Assert.Equal("T-Rex", FileVersionInfo.GetVersionInfo(typeof(MainWindow).Assembly.Location).FileDescription);
    }

    [AvaloniaFact]
    public void Trex_brand_variants_preserve_the_authoritative_full_source_image()
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "Trex.slnx"))) repository = repository.Parent;
        Assert.NotNull(repository);
        foreach (var variant in new[] { "trex.svg", "trex-mono.svg", "trex-dark.svg", "trex-light.svg", "trex-small.svg" })
        {
            using var stream = File.OpenRead(Path.Combine(repository.FullName, "src", "Trex.Desktop", "Assets", variant));
            using var reader = new StreamReader(stream);
            var svg = reader.ReadToEnd();
            Assert.Contains("viewBox=\"0 0 1254 1254\"", svg);
            var encoded = System.Text.RegularExpressions.Regex.Match(svg, "data:image/png;base64,([^\"]+)").Groups[1].Value;
            Assert.Equal("6093630723E41250BE7421132FE62507B49A5853E1EFB18FFDD9C81944327102",
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Convert.FromBase64String(encoded))));
        }
    }

    [AvaloniaFact]
    public void Shell_keeps_downloads_and_developer_pages_reachable()
    {
        var home = Path.Combine(Path.GetTempPath(), "tirex-shell-" + Guid.NewGuid().ToString("N"));
        var core = new TrexCore(PlatformFactory.Create(home)); core.Settings.FirstRunComplete = true;
        var workspace = new Workspace(core, null); var main = new MainWindow(workspace);
        try
        {
            var nav = main.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("nav")).ToList();
            // Query the logical tree before the window opens through the public navigation contract.
            // Skills is reachable from the sidebar: a page with no way in is a page nobody finds.
            Assert.Equal(new[] { "home", "room", "projects", "agents", "skills", "memory", "connections", "sessions", "settings", "downloads" }, MainWindow.PrimaryNavigation);
            Assert.Equal("AI Team", main.Page<Trex.Desktop.Pages.AgentsPage>("agents").Title);
            Assert.Equal("Tools", main.Page<Trex.Desktop.Pages.ConnectionsPage>("connections").Title);
            Assert.Equal("Past activity", main.Page<Trex.Desktop.Pages.SessionsPage>("sessions").Title);
            Assert.NotNull(main.Page<Trex.Desktop.Pages.SkillsPage>("skills"));
            Assert.NotNull(main.Page<Trex.Desktop.Pages.RoomPage>("room"));
            Assert.Equal("T-Rex", main.Title);
        }
        finally { main.Close(); workspace.Shutdown(); }
    }
}
