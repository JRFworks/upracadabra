using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Media;
using System.Windows.Documents;
using Upracadabra.Core.Catalog;

namespace Upracadabra.App;

// A local package logo, bundled art or initials. Presentation only.
public sealed class AppBadge : FrameworkElement
{
    private static readonly string[] Tints = ["#414176", "#265670", "#534277", "#22585C", "#62405D", "#654836"];
    private static readonly Geometry Ribbon = Geometry.Parse("F1 M4,14 L10,10 34,29 34,3 44,8 44,40 34,45 4,17Z M4,31 L34,3 34,15 10,38 4,34Z");
    private static readonly Geometry Loop = Geometry.Parse("M17.5,27.75 V14.5 A9.5,9.5 0 0 1 36.33,12.7");
    private static readonly Lazy<BitmapFrame?> OwnIcon = new(ReadBundledIcon);
    private static readonly Lazy<string?> PackageFamily = new(ReadPackageFamily);

    private static string? ReadPackageFamily()
    {
#if STORE_PACKAGE
        try { return global::Windows.ApplicationModel.Package.Current.Id.FamilyName; }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
#endif
        return null;
    }

    private static BitmapFrame? ReadBundledIcon()
    {
        try
        {
            var icon = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/upracadabra.ico"));
            if (icon is null) return null;
            using var stream = icon.Stream;
            var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames.MaxBy(f => f.PixelWidth);
            frame?.Freeze();
            return frame;
        }
        catch (Exception ex) when (ex is IOException or FormatException or NotSupportedException or InvalidOperationException)
        {
            return null; // Fall back to the normal initials tile.
        }
    }

    internal static AppLogoCache? Logos { get; set; }
    private BitmapSource? packageLogo;
    private int logoGeneration;

    public AppBadge()
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        DataContextChanged += (_,_) => RequestLogo();
        IsVisibleChanged += (_,_) => RequestLogo();
        SetResourceReference(TextElement.ForegroundProperty, "Ink");
    }

    private async void RequestLogo()
    {
        var generation = ++logoGeneration;
        packageLogo = null;
        InvalidateVisual();
        if (!IsVisible || Logos is not { } logos || SystemParameters.HighContrast ||
            DataContext is not AppRow row || RowPresentation.HasOwnIcon(row, PackageFamily.Value)) return;
        LogoKey? key = (LogoKey?)PackageLogoKey.For(row) ?? DesktopLogoKey.For(row);
        if (key is null) return;
        var image = await logos.GetAsync(key);
        // WPF can reuse the same cell for another app while Windows is reading.
        if (generation != logoGeneration || !ReferenceEquals(row, DataContext) || image is null) return;
        packageLogo = image;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (DataContext is not AppRow row) return;
        var name = RowPresentation.Title(row, DateTimeOffset.UtcNow).Trim();
        var initial = name.Length == 0 ? "?" : StringInfo.GetNextTextElement(name).ToUpperInvariant();
        var highContrast = SystemParameters.HighContrast || TryFindResource("HighContrast") is true;
        var tile = new Rect(0,0,48,48);
        if (!highContrast && RowPresentation.HasOwnIcon(row, PackageFamily.Value) && OwnIcon.Value is { } icon)
        {
            dc.DrawRoundedRectangle(Brush("#242040"), null, tile, 13, 13);
            dc.DrawImage(icon, new Rect(3, 3, 42, 42));
            return;
        }
        if (!highContrast && packageLogo is not null)
        {
            var scale = 48d / Math.Max(packageLogo.PixelWidth, packageLogo.PixelHeight);
            var width = packageLogo.PixelWidth * scale;
            var height = packageLogo.PixelHeight * scale;
            dc.DrawImage(packageLogo, new Rect((48 - width) / 2, (48 - height) / 2, width, height));
            return;
        }
        if (!highContrast && (row.Installed.PackageFamilyName?.ToLowerInvariant() is "openai.codex_2p2nqsd0c76g0" or "openai.chatgpt-desktop_2p2nqsd0c76g0")
            && name.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase))
        {
            dc.DrawRoundedRectangle(Brushes.WhiteSmoke, null, tile, 13, 13);
            dc.PushTransform(new ScaleTransform(.84,.84,24,24));
            var pen = new Pen(Brushes.Black,2.7) { LineJoin=PenLineJoin.Round, StartLineCap=PenLineCap.Round, EndLineCap=PenLineCap.Round };
            for (var i=0; i<6; i++)
            {
                dc.PushTransform(new RotateTransform(i*60,24,24));
                dc.DrawGeometry(null,pen,Loop);
                dc.Pop();
            }
            dc.Pop();
            return;
        }
        if (!highContrast && RowPresentation.RuntimeArchitecture(row) is not null)
        {
            dc.DrawRoundedRectangle(Brush("#352960"),null,tile,13,13);
            dc.PushTransform(new ScaleTransform(.84,.84,24,24));
            dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(197,169,255),Color.FromRgb(146,105,253),90),null,Ribbon);
            dc.Pop();
            return;
        }
        if (!highContrast && AppArtwork.For(row) is { } drawing)
        {
            dc.DrawDrawing(drawing);
            return;
        }
        var (letters, color, accent) = Core.Providers.AdobeReleases.ProductCode(row.Installed) switch
        {
            "ILST" => ("Ai", "#401B0A", "#FFAC45"),
            "LRCC" => ("Lr", "#052F4D", "#67CEFF"),
            "PPRO" => ("Pr", "#26205A", "#C3ADFF"),
            "AME" => ("Me", "#26205A", "#C3ADFF"),
            "PHSP" or "PHSPBETA" => ("Ps", "#09254A", "#5DBDFF"),
            _ => name switch
            {
                "Git" => ("Git", "#962F21", "#FFF0D8"),
                "Bitwarden" => ("Bw", "#2155B9", "#F2F6FF"),
                "Microsoft Edge" => ("Ed", "#074774", "#68EBD4"),
                "Oracle VirtualBox" => ("Vb", "#1D4672", "#A3D7FF"),
                "Microsoft Edge integration" => ("Ed", "#23425C", "#AACCD4"),
                _ when name.StartsWith("PowerToys (Preview)", StringComparison.Ordinal) => ("Pt", "#433470", "#DED1FF"),
                _ when name.StartsWith("PowerShell ", StringComparison.Ordinal) => (">_", "#13518D", "#F0FBFF"),
                "Adobe Acrobat (64-bit)" or "Adobe Acrobat" => ("Ac", "#A71B32", "#FFFFFF"),
                "Adobe Acrobat integration" => ("Ac", "#613142", "#FFBDC7"),
                "Adobe Creative Cloud" => ("Cc", "#AE2A4C", "#FFFFFF"),
                "Adobe Express Photos" => ("Ex", "#4A2689", "#FFBDDF"),
                "Adobe Genuine Service" => ("Gs", "#623444", "#FFD1D6"),
                "Adobe notifications" => ("An", "#623444", "#FFD1D6"),
                _ => (initial, Tints[initial[0] % Tints.Length], "#FFFFFF")
            }
        };
        var background = highContrast ? (Brush)FindResource("Raised") : Brush(color);
        var ink = highContrast ? (Brush)FindResource("Ink") : Brush(accent);
        dc.DrawRoundedRectangle(background,highContrast ? new Pen(ink,1) : null,tile,13,13);
        var text = new FormattedText(letters,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,
            new Typeface("Segoe UI Semibold"),21,ink,VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text,new Point((48-text.Width)/2,(48-text.Height)/2));
    }

    private static Brush Brush(string color) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
}
