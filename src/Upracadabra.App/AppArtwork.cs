using System.Windows;
using System.Windows.Media;
using Upracadabra.Core.Catalog;

namespace Upracadabra.App;

// Local, size-independent artwork for common catalog identities. These marks
// are presentation only. Nothing here can match or authorize an update.
internal static class AppArtwork
{
    internal static Drawing? For(AppRow row)
    {
        if (row.Installed is { Name: "Spotify", PackageFamilyName: { } family } &&
            family.StartsWith("SpotifyAB.SpotifyMusic_", StringComparison.OrdinalIgnoreCase))
            return Spotify;

        var id = row.Catalog is { IdentityConflict: false, Confidence: MatchConfidence.High,
            Latest: { SourceId: ManifestResolver.PublicSourceId } latest } ? latest.PackageId : null;
        if (id is null && !row.Catalog.IdentityConflict && row.Catalog.DisplayLatest?.Binding is
            { ProviderId: Core.Providers.DesktopReleases.Id } binding && binding.Binds(row.Installed))
            id = binding.PackageId;
        if (row.Catalog.PythonSetup is not null) return Python;
        return id switch
        {
            "Bitwarden.Bitwarden" => Bitwarden,
            "Git.Git" => Git,
            "Google.Chrome" => Chrome,
            "Microsoft.Edge" => Edge,
            "Microsoft.VisualStudioCode" => Code,
            "Spotify.Spotify" => Spotify,
            _ when id?.StartsWith("Python.Python.3.", StringComparison.Ordinal) == true => Python,
            _ => null
        };
    }

    private static Drawing Mark(Action<DrawingContext> paint)
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open()) paint(dc);
        drawing.Freeze();
        return drawing;
    }

    private static Color ColorOf(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    private static Brush Fill(string hex) => new SolidColorBrush(ColorOf(hex));
    private static Brush Shade(string a, string b, double angle) => new LinearGradientBrush(ColorOf(a), ColorOf(b), angle);
    private static void Path(DrawingContext dc, Brush color, string path) => dc.DrawGeometry(color, null, Geometry.Parse(path));
    private static void Dot(DrawingContext dc, Brush color, double x, double y, double size) => dc.DrawEllipse(color, null, new(x, y), size, size);

    private static readonly Drawing Bitwarden = Mark(dc =>
    {
        dc.DrawRoundedRectangle(Fill("#175DDD"), null, new(1,1,46,46), 8, 8);
        Path(dc, Brushes.White, "M9,8 H39 V27 Q39,36 24,44 Q9,36 9,27 Z");
        Path(dc, Fill("#175DDD"), "M24,13 H34 V27 Q34,33 24,38 Z");
    });

    private static readonly Drawing Git = Mark(dc =>
    {
        dc.PushTransform(new RotateTransform(45,24,24));
        dc.DrawRoundedRectangle(Fill("#F44932"), null, new(6.5,6.5,35,35), 4, 4);
        dc.Pop();
        var line = new Pen(Brushes.White, 3);
        dc.DrawLine(line, new(13.7,10), new(33.5,29.8));
        dc.DrawLine(line, new(23.6,19), new(23.6,36));
        Dot(dc, Brushes.White, 23.6, 19.8, 3.7);
        Dot(dc, Brushes.White, 23.6, 35.5, 3.7);
        Dot(dc, Brushes.White, 33.5, 29.8, 3.7);
    });

    private static readonly Drawing Chrome = Mark(dc =>
    {
        Dot(dc, Fill("#EF392D"), 24,24,23.7);
        Path(dc, Fill("#FDC013"), "M24,12 H44.4 A23.7,23.7 0 0 1 20.2,47.4 L13.6,30 Z");
        Path(dc, Fill("#229748"), "M3.3,12.4 L13.6,30 L34.4,30 L24.2,47.7 A23.7,23.7 0 0 1 3.3,12.4 Z");
        Dot(dc, Brushes.White, 24,24,12);
        Dot(dc, Fill("#1973E8"), 24,24,9.5);
    });

    private static readonly Drawing Code = Mark(dc =>
    {
        Path(dc, Fill("#0077BD"), "M1,15 L7,10 L34,30 L34,1 L46,7 V41 L34,47 L1,18 Z");
        Path(dc, Fill("#168CD3"), "M1,30 L34,1 L34,16 L7,38 L1,34 Z");
        Path(dc, Shade("#65C7FA", "#3195D7", 90), "M34,1 L47,7 V41 L34,47 Z");
    });

    private static readonly Drawing Python = Mark(dc =>
    {
        var half = Geometry.Parse("M13,12 V7 C13,-1 35,-1 35,7 V16 Q35,23 28,23 H19 Q11,23 11,31 V35 H7 C-1,35 -1,14 7,14 H24 V12 Z");
        dc.DrawGeometry(Shade("#5E9ACC","#266492",55), null, half);
        Dot(dc, Brushes.White, 18,7,2.1);
        dc.PushTransform(new RotateTransform(180,24,24));
        dc.DrawGeometry(Shade("#FFCD37","#FFE989",30), null, half);
        Dot(dc, Brushes.White, 18,7,2.1);
        dc.Pop();
    });

    private static readonly Drawing Spotify = Mark(dc =>
    {
        Dot(dc, Fill("#1ED760"), 24,24,23.6);
        for (int i = 0; i < 3; i++)
        {
            var line = new Pen(Fill("#101919"), 4 - i * .65) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.PushTransform(new MatrixTransform(1 - i * .08,0,0,1,i * 1.55,i * 7));
            dc.DrawGeometry(null, line, Geometry.Parse("M9,16 Q25,11 39,19.5"));
            dc.Pop();
        }
    });

    private static readonly Drawing Edge = Mark(dc =>
    {
        Path(dc, Shade("#0DA3E7", "#0252A7", 70), "M1,28 C-3,9 21,-5 33,14 C15,11 9,27 27,33 Q36,36 45,32 C37,54 5,52 1,28 Z");
        Path(dc, Shade("#0E81CD", "#06327B", 80), "M23,14 C16,23 23,35 43,32 Q46,31 44,35 C28,56 -1,34 17,18 Z");
        Path(dc, Shade("#0FA1E6", "#2BEA9B", -15), "M1,26 C-2,1 30,-9 44,11 C56,32 25,36 24,24 C36,24 20,2 1,26 Z");
    });
}
