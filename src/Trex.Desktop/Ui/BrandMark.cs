using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;

namespace Trex.Desktop.Ui;

/// <summary>The supplied T-Rex brand image. Resized copies are shared for the application lifetime.</summary>
public sealed class BrandMark : Image
{
    private static readonly Bitmap Light = new(AssetLoader.Open(new Uri("avares://T-Rex/Assets/trex-light-256.png")));
    private static readonly Bitmap Dark = new(AssetLoader.Open(new Uri("avares://T-Rex/Assets/trex-dark-256.png")));
    public string Variant { get; private set; } = "light";

    public BrandMark(double size)
    {
        Width = size; Height = size;
        AutomationProperties.SetName(this, "T-Rex");
        ActualThemeVariantChanged += (_, _) => Update();
        Update();
    }

    private void Update()
    {
        var dark = ActualThemeVariant == ThemeVariant.Dark || ActualThemeVariant?.InheritVariant == ThemeVariant.Dark;
        Variant = dark ? "dark" : "light";
        Source = dark ? Dark : Light;
    }
}
