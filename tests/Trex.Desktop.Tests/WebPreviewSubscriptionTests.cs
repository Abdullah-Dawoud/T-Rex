using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;
using Trex.Core;
using Trex.Core.Platform;
using Trex.Desktop.Pages;

namespace Trex.Desktop.Tests;

// Work order item 147: every preview subscribed to the window's dialog and palette and never unsubscribed.
public sealed class WebPreviewSubscriptionTests
{
    private static int Handlers(AvaloniaObject target)
    {
        for (var type = target.GetType(); type is not null; type = type.BaseType)
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (field.FieldType == typeof(EventHandler<AvaloniaPropertyChangedEventArgs>))
                    return (field.GetValue(target) as Delegate)?.GetInvocationList().Length ?? 0;
        throw new InvalidOperationException("No PropertyChanged backing field found.");
    }

    [AvaloniaFact]
    public void Opening_and_closing_twenty_previews_leaves_the_window_handler_count_unchanged()
    {
        var core = new TrexCore(PlatformFactory.Create(Path.Combine(Path.GetTempPath(), "trex-preview-subs-" + Guid.NewGuid().ToString("N"))));
        core.Settings.FirstRunComplete = true; core.Settings.CheckForUpdates = false;
        var workspace = new Workspace(core, null);
        var main = new MainWindow(workspace);
        var host = new Window { Width = 800, Height = 600 };
        try
        {
            host.Show();
            var dialogs = Handlers(main.Dialogs);
            var palette = Handlers(main.Palette);
            for (var i = 0; i < 20; i++)
            {
                var preview = new WebPreview(main);
                host.Content = preview;   // shown: subscribed
                Assert.Equal(dialogs + 1, Handlers(main.Dialogs));
                host.Content = null;      // closed
            }
            Assert.Equal(dialogs, Handlers(main.Dialogs));
            Assert.Equal(palette, Handlers(main.Palette));
        }
        finally { host.Close(); main.Close(); workspace.Shutdown(); }
    }
}

// Work order item 148: a navigation wrote the full local file path into the address bar.
public sealed class WebPreviewAddressTests
{
    [Fact]
    public void A_local_file_leaves_the_address_bar_empty_and_a_server_address_is_shown()
    {
        var file = new Uri(Path.Combine(Path.GetTempPath(), "trex-address", "page.html"));
        Assert.Equal("", WebPreview.AddressText(file));
        Assert.Equal("http://localhost:5173/", WebPreview.AddressText(new Uri("http://localhost:5173/")));
    }
}
