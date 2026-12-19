namespace Upracadabra.Core.Catalog;

public static class InstallerLinkPolicy
{
    public static bool IsExactInstaller(ReleaseMetadata selected, ReleaseMetadata manifest) =>
        Same(selected.SourceId, manifest.SourceId) && Same(selected.PackageId, manifest.PackageId) &&
        selected.Version == manifest.Version && selected.Channel == manifest.Channel &&
        Same(selected.Architecture, manifest.Architecture) && Same(selected.InstallerType, manifest.InstallerType) &&
        Same(selected.Scope, manifest.Scope) && IsSafeHttps(manifest.InstallerUri);

    public static bool IsSafeHttps(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps ||
            string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0) return false;
        var raw = uri.OriginalString;
        return !raw.Any(char.IsControl) && !Uri.UnescapeDataString(raw).Any(char.IsControl);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
