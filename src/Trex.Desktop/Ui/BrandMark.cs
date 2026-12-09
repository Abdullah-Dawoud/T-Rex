using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;

namespace Trex.Desktop.Ui;

/// <summary>The supplied T-Rex brand image. Resized copies are shared for the application lifetime.</summary>
public sealed class BrandMark : Image
{
    /// <summary>Below this many pixels the mark is drawn from the optical-size asset: the same head with the thin strokes and inner detail
    /// dropped, silhouette only, so it stays legible at the size the header and the sidebar use. At or above it the master carries the
    /// detail the drawing was made for. The masters are untouched by the optical variant.</summary>
    public const double OpticalBelow = 40;

    private static readonly Bitmap Light = Load("trex-light-256.png");
    private static readonly Bitmap Dark = Load("trex-dark-256.png");
    private static readonly Bitmap LightOptical = Load("trex-light-32-optical.png");
    private static readonly Bitmap DarkOptical = Load("trex-dark-32-optical.png");
    public string Variant { get; private set; } = "light";

    public BrandMark(double size)
    {
        Width = size; Height = size;
        AutomationProperties.SetName(this, "T-Rex");
        ActualThemeVariantChanged += (_, _) => Update();
        Update();
    }

    private static Bitmap Load(string asset) => new(AssetLoader.Open(new Uri($"avares://T-Rex/Assets/{asset}")));

    private void Update()
    {
        var dark = ActualThemeVariant == ThemeVariant.Dark || ActualThemeVariant?.InheritVariant == ThemeVariant.Dark;
        Variant = dark ? "dark" : "light";
        Source = Width < OpticalBelow
            ? dark ? DarkOptical : LightOptical
            : dark ? Dark : Light;
    }
}
