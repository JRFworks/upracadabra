using Upracadabra.Core.Inventory;

namespace Upracadabra.Core.Providers;

// These identifiers select read-only metadata. They never synthesize an installed WinGet binding.
internal static class DesktopProductIndex
{
    internal const string BitwardenCode = "173a9bac-6f0d-50c4-8202-4744c69d091a";
    internal const string Git = "Git.Git", Edge = "Microsoft.Edge", Bitwarden = "Bitwarden.Bitwarden",
        PowerToys = "Microsoft.PowerToys", PowerShell = "Microsoft.PowerShell", VirtualBox = "Oracle.VirtualBox",
        Upscayl = "Upscayl.Upscayl", DupeGuru = "dupeGuru.dupeGuru";

    internal static IndependentProductProof? Identify(InstalledApp app)
    {
        if (app.PackageFamilyName is not null || app.InstanceCorrelation is not null
            || app.IdentityEvidenceIncomplete || app.ConflictingVersions || app.HasConflictingKnownChannels
            || app.Scope is not ("machine" or "user") || app.Channel is not (null or "")
            || app.ObservedChannels.Any(x => x != "") || app.ObservedVersions.Any(x => x != app.InstalledVersion)
            || !NumericReleaseVersion.TryParse(app.InstalledVersion, false, out var parts)
            || parts.Length < 3 || app.IdentityEvidence.Count is < 1 or > 3) return null;

        if (app.UniqueRegistration() is not { View: "32" or "64" } registration
            || app.IdentityEvidence.Count(w => w.Kind == "winget-arp") > 1) return null;
        var key = registration.Key;
        var mirrors = app.IdentityEvidence.Count(w => w.Kind == "registry") == 2;
        var view = mirrors ? (app.CatalogPackageId?.StartsWith(@"ARP\User\X64\", StringComparison.OrdinalIgnoreCase) == true ? "64" : "32")
            : registration.View;
        var arp = $@"ARP\{(app.Scope == "machine" ? "Machine" : "User")}\{(view == "64" ? "X64" : "X86")}\{key}";
        var hasArp = app.IdentityEvidence.Any(w => w.Kind == "winget-arp");
        if (app.IdentityEvidence.Any(w => w.Scope != app.Scope || w.Publisher != app.Publisher ||
            w.Name != app.Name || w.Version != app.InstalledVersion ||
            (w.Kind != "registry" && (w.Kind != "winget-arp" || !arp.Equals(w.Key, StringComparison.OrdinalIgnoreCase))))
            || app.CatalogPackageId is not null && (!hasArp || !arp.Equals(app.CatalogPackageId, StringComparison.OrdinalIgnoreCase)))
            return null;

        bool guid = (Guid.TryParseExact(key, "B", out var id) || Guid.TryParseExact(key, "D", out id))
            && id != Guid.Empty && Guid.TryParse(app.ProductCode, out var product) && product == id;
        bool KeyIs(string expected) => key.Equals(expected, StringComparison.OrdinalIgnoreCase) &&
            (expected.Equals(app.ProductCode, StringComparison.OrdinalIgnoreCase) ||
             app.ProductCode is null && app.Identity == $"registry:{app.Scope}:{view}:{key}");
        var version = app.InstalledVersion;
        var package = (app.Name, app.Publisher) switch
        {
            ("Git", "The Git Development Community") when view == "64" && KeyIs("Git_is1")
                && app.InstallerType is null or "exe" or "inno" && app.Architecture is null or "x64" or "arm64" => Git,
            ("Microsoft Edge", "Microsoft Corporation") when app.Scope == "machine" && KeyIs("Microsoft Edge")
                && app.InstallerType is null or "exe" && parts.Length == 4 => Edge,
            ("Bitwarden", "Bitwarden Inc.") when guid && id == new Guid(BitwardenCode)
                && app.InstallerType is null or "exe" or "nullsoft" && parts.Length == 3 => Bitwarden,
            (_, "Nayam Amarshe") when (app.Name == "Upscayl" || app.Name == $"Upscayl {version}")
                && guid && id == new Guid("2e801529-9c6a-5917-960e-278558728760")
                && view == "64" && app.Scope == "machine" && app.InstallerType is null or "exe" or "nullsoft" => Upscayl,
            (_, "Hardcoded Software") when app.Name == $"dupeGuru {version}" && KeyIs("dupeGuru")
                && app.Scope == "machine" && app.InstallerType is null or "exe" => DupeGuru,
            (_, "Oracle and/or its affiliates") when guid && hasArp && view == "64" && app.Name == $"Oracle VirtualBox {version}"
                && app.Scope == "machine" && app.InstallerType == "msi" && parts.Length == 3 => VirtualBox,
            (_, "Microsoft Corporation") when guid && hasArp && app.Scope == "machine" && view == "32"
                && app.InstallerType == "exe" && parts.Length == 4 && parts[3] == 0 &&
                (app.Name == $"PowerShell {version}-x64" || app.Name == $"PowerShell {version}-arm64") => PowerShell,
            ("PowerToys (Preview) x64" or "PowerToys (Preview) ARM64", "Microsoft Corporation")
                when guid && (view == "32" || mirrors) && parts.Length == 4 && parts[3] == 0
                && app.InstallerType is null or "exe" or "burn" && Store.PowerToysStore.IsSupported(app) => PowerToys,
            _ => null
        };
        return package is null ? null : new(package, "stable", true,
            $"Reviewed {package} desktop registration, scope, publisher, product and version evidence.");
    }
}
