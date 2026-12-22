using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;

namespace Trex.Desktop.Ui;

/// <summary>
/// The brand image: T-Rex's head facing right, or (for the Spino side) the spinosaurus drawn in the same style, facing left.
/// Resized copies are shared for the application lifetime.
/// </summary>
public sealed class BrandMark : Image
{
    // The master for the size it is drawn at: scaling a 256 px picture down to 30 px broke its lines.
    private static readonly Dictionary<string, Bitmap> Pictures = new(StringComparer.Ordinal);

    private static Bitmap Picture(string name, double size)
    {
        var key = name + (size <= 40 ? "-64" : size <= 72 ? "-128" : "-256");
        lock (Pictures) return Pictures.TryGetValue(key, out var known) ? known : Pictures[key] = new(AssetLoader.Open(new Uri($"avares://T-Rex/Assets/{key}.png")));
    }

    public string Variant { get; private set; } = "light";
    public bool IsSpino { get; }

    public BrandMark(double size, bool spino = false)
    {
        Width = size; Height = size;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        IsSpino = spino;
        AutomationProperties.SetName(this, spino ? "Spino" : "T-Rex");
        ActualThemeVariantChanged += (_, _) => Update();
        Update();
    }

    private void Update()
    {
        var dark = ActualThemeVariant == ThemeVariant.Dark || ActualThemeVariant?.InheritVariant == ThemeVariant.Dark;
        Variant = dark ? "dark" : "light";
        Source = Picture(IsSpino ? "spino" : dark ? "trex-dark" : "trex-light", Width);
    }
}
