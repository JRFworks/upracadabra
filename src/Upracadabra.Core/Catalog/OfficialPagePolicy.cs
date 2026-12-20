using System.Text.RegularExpressions;

namespace Upracadabra.Core.Catalog;

public static class OfficialPagePolicy
{
    // Metadata may identify a vendor page, never an executable/asset acquisition URL.
    public static bool IsPageUri(Uri? uri)
    {
        if (!InstallerLinkPolicy.IsSafeHttps(uri)) return false;
        var value=Uri.UnescapeDataString(uri!.AbsolutePath+uri.Query);
        return !Regex.IsMatch(value,@"\.(exe|msi|msp|msu|msix|msixbundle|appx|appxbundle|appinstaller|nupkg|cab|zip|7z|rar|dmg|pkg|deb|rpm|tar|tgz|txz|tbz2|gz|bz2|xz|zst|iso|img|bin|appimage|apk)(?:$|[/?&#])",RegexOptions.IgnoreCase)
            && !Regex.IsMatch(value,@"/releases/(?:latest/)?download/",RegexOptions.IgnoreCase)
            && !Regex.IsMatch(Uri.UnescapeDataString(uri.Query),@"[?&](token|access_token|api_key|apikey|authorization|credential|password|secret|sig|signature|download)=(?!false(?:&|$)|0(?:&|$))",RegexOptions.IgnoreCase);
    }

    public static bool IsActionable(AppRow row) => !row.IsStale && row.Catalog.Confidence==MatchConfidence.High
        && row.Catalog.Outcome==CheckOutcome.Success && row.Catalog.Latest?.SourceId==ManifestResolver.PublicSourceId
        && row.Catalog.Link.Kind is DownloadKind.OfficialPage or DownloadKind.StorePage && IsPageUri(row.Catalog.Link.Uri);

    public static DownloadLink Sanitize(AppRow row) => IsActionable(row) ? row.Catalog.Link
        : new(DownloadKind.Unavailable,null,row.IsStale ? "Select Check now to verify the publisher website." : "An official vendor page has not been verified for this record.");
}
