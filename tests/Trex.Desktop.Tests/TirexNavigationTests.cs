using Trex.Core.Sessions;
using Trex.Desktop.Pages;
using Trex.Desktop.Ui;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xunit;

namespace Trex.Desktop.Tests;

public sealed class TirexNavigationTests
{
    [AvaloniaFact]
    public void Informational_text_is_selectable_but_button_labels_do_not_capture_clicks()
    {
        var text = Kit.Text("Copy this status");
        var label = Kit.Text("Activate");
        var button = new Button { Content = label };
        var window = new Window { Content = Kit.Column(4, text, button) };
        window.Show(); window.UpdateLayout();
        try
        {
            Assert.IsAssignableFrom<SelectableTextBlock>(text);
            Assert.True(text.IsHitTestVisible);
            Assert.False(label.IsHitTestVisible);
        }
        finally { window.Close(); }
    }
}
