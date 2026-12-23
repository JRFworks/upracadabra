using System.Windows.Media;
using System.Windows.Media.Imaging;
using Upracadabra.Core.Catalog;
using Windows.Graphics.Imaging;
using Windows.Management.Deployment;
using WinDecoder = Windows.Graphics.Imaging.BitmapDecoder;

namespace Upracadabra.App;

internal abstract record LogoKey;

// Visuals only. Resolve a current-user registration again before asking Windows
// for its logo. Never interpret display names, paths, shell commands or URLs.
internal sealed record PackageLogoKey(string FullName, string Family, string Publisher) : LogoKey
{
    internal static PackageLogoKey? For(AppRow row)
    {
        var app = row.Installed;
        if (row.IsStale || row.Catalog.IdentityConflict || app.IdentityEvidenceIncomplete ||
            app.ConflictingVersions || app.HasConflictingKnownChannels ||
            app is not { InstallerType: "msix", Scope: "user", PackageFamilyName: { } family } ||
            app.IdentityEvidence.Count(w => w.Kind == "msix") != 1) return null;
        var witness = app.IdentityEvidence.First(w => w.Kind == "msix");
        if (witness is not { Scope: "user", PublisherIdentity: { Length: > 0 } publisher, FullName: { } full } ||
            full.Split('_') is not [var name, var version, var arch, _, var suffix] ||
            !full.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') ||
            name != witness.Name || suffix.Length != 13 || name + "_" + suffix != witness.Key ||
            !family.Equals(witness.Key, StringComparison.OrdinalIgnoreCase) ||
            version != app.InstalledVersion || version != witness.Version || !Version.TryParse(version, out _) ||
            arch != app.Architecture || arch != witness.Architecture ||
            app.IdentityEvidence.Any(w => w.Kind is not ("msix" or "winget-msix") ||
                !full.Equals(w.FullName, StringComparison.OrdinalIgnoreCase) || version != w.Version))
            return null;
        return new(full, witness.Key, publisher);
    }
}

internal sealed class AppLogoCache(Func<LogoKey, CancellationToken, Task<BitmapSource?>> read)
{
    // Task sharing covers rows, the inspector and review dialogs. Bound both
    // memory and outstanding Windows calls even during rapid virtual scrolling.
    internal const int Capacity = 256;
    private long sequence;
    private readonly Dictionary<LogoKey, (long Access, Task<BitmapSource?> Image)> images = [];
    private readonly SemaphoreSlim slots = new(2);

    internal Task<BitmapSource?> GetAsync(LogoKey key)
    {
        lock (images)
        {
            if (images.TryGetValue(key, out var hit))
            {
                images[key] = (++sequence, hit.Image);
                return hit.Image;
            }
            if (images.Count >= Capacity)
            {
                // Keep the visible rows hot even when a long list mixes
                // package and desktop icons. Never evict work in progress.
                LogoKey? expired = null;
                var oldest = long.MaxValue;
                foreach (var (candidate, entry) in images)
                {
                    if (entry.Access >= oldest || !entry.Image.IsCompleted) continue;
                    (oldest, expired) = (entry.Access, candidate);
                }
                if (expired is null) return Task.FromResult<BitmapSource?>(null);
                images.Remove(expired);
            }
            var image = LoadAsync(key);
            images[key] = (++sequence, image);
            return image;
        }
    }

    private async Task<BitmapSource?> LoadAsync(LogoKey key)
    {
        await slots.WaitAsync().ConfigureAwait(false);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            return await Task.Run(() => read(key, timeout.Token)).ConfigureAwait(false);
        }
        catch (Exception) { return null; } // An icon failure must never affect an app check.
        finally { slots.Release(); }
    }

    internal static Task<BitmapSource?> ReadAsync(LogoKey key, CancellationToken token) => key switch
    {
        PackageLogoKey package => PackageLogos.ReadWindowsLogoAsync(package, token),
        DesktopLogoKey desktop => Task.FromResult(DesktopLogos.Read(desktop, token)),
        _ => Task.FromResult<BitmapSource?>(null)
    };
}

internal static class PackageLogos
{
    internal static async Task<BitmapSource?> ReadWindowsLogoAsync(PackageLogoKey key, CancellationToken token)
    {
        var package = new PackageManager().FindPackageForUser("", key.FullName);
        if (package is null || package.Id.FullName != key.FullName || package.Id.FamilyName != key.Family ||
            package.Id.Publisher != key.Publisher || package.IsFramework || package.IsResourcePackage ||
            package.IsDevelopmentMode || package.SignatureKind == Windows.ApplicationModel.PackageSignatureKind.None)
            return null;

        var size = new Windows.Foundation.Size(80, 80);
        // Prefer the actual Start menu artwork for a single named app. Some
        // packages have only an integration or several unrelated launchers.
        try
        {
            var entries = await package.GetAppListEntriesAsync().AsTask(token);
            if (entries.Count == 1 && entries[0].AppUserModelId.StartsWith(key.Family + "!", StringComparison.OrdinalIgnoreCase)
                && await DecodeAsync(entries[0].DisplayInfo.GetLogo(size), token) is { } appLogo) return appLogo;
        }
        catch (Exception) when (!token.IsCancellationRequested) { }
        token.ThrowIfCancellationRequested();
        return await DecodeAsync(package.GetLogoAsRandomAccessStreamReference(size), token);
    }

    private static async Task<BitmapSource?> DecodeAsync(Windows.Storage.Streams.RandomAccessStreamReference? logo, CancellationToken token)
    {
        if (logo is null) return null;
        using var stream = await logo.OpenReadAsync().AsTask(token);
        if (stream.Size is 0 or > 1_048_576) return null;
        var decoder = await WinDecoder.CreateAsync(WinDecoder.PngDecoderId, stream).AsTask(token);
        if (decoder.PixelWidth is < 8 or > 1024 || decoder.PixelHeight is < 8 or > 1024) return null;
        var scale = Math.Min(1, 80d / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var width = (uint)Math.Round(decoder.PixelWidth * scale);
        var height = (uint)Math.Round(decoder.PixelHeight * scale);
        if (width < height / 2 || height < width / 2) return null;
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform { ScaledWidth = width, ScaledHeight = height },
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(token);
        var data = pixels.DetachPixelData();
        if (data.Length != width * height * 4) return null;
        // Some background components use a transparent placeholder.
        var visible = 0;
        for (int i = 3; i < data.Length; i += 4)
            if (data[i] >= 64) visible++;
        if (visible < Math.Max(4, width * height / 100)) return null;
        var bitmap = BitmapSource.Create((int)width, (int)height, 96, 96, PixelFormats.Pbgra32, null, data, (int)width * 4);
        bitmap.Freeze();
        return bitmap;
    }
}
