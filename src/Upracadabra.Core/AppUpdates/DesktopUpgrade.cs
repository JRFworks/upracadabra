using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using static Upracadabra.Core.Providers.DesktopProductIndex;

namespace Upracadabra.Core.AppUpdates;

public sealed class DesktopUpgradeBusyException(string id)
    : InvalidOperationException(DesktopUpgrade.Notice(id) ?? "Close the app before updating.");

// A reviewed product ID is only a search key. It is never a substitute for
// local and scoped WinGet installed-version checks or a pin-aware default.
public static class DesktopUpgrade
{
    public const string VirtualBoxFamily = "{C4BAD770-BFE8-4D2C-A592-693028A7215B}";
    public static bool Applies(string? id) => id is Git or Bitwarden or VirtualBox;

    // NSIS registers this product without braces. Preserve the canonical snapshot
    // identity and use the witnessed spelling for the WinGet installed catalog.
    public static string? NativeCode(InstalledApp app) =>
        app.IdentityEvidence.FirstOrDefault(w => w.Kind == "registry"
            && w.Key.Equals(BitwardenCode, StringComparison.OrdinalIgnoreCase)) is { } witness
        && Guid.TryParseExact(app.ProductCode, "B", out var code) && code == new Guid(BitwardenCode)
            ? witness.Key : app.ProductCode;

    public static string? LocalId(InstalledApp app) => app.CatalogPackageId ??
        (RegistryBitwarden(app) ? $@"ARP\Machine\X64\{NativeCode(app)}" : null);

    internal static bool RegistryBitwarden(InstalledApp app) =>
        app is { Scope: "machine", CatalogPackageId: null, IdentityEvidence: [{ Kind: "registry", View: "64" }] }
        && NativeCode(app)?.Equals(BitwardenCode, StringComparison.OrdinalIgnoreCase) == true
        && IndependentIdentityRules.Resolve(app).Proof?.NativePackageId == Bitwarden;

    internal static string? Candidate(InstalledApp app)
    {
        if (app.Channel != "" || app.Scope != "machine" || app.ConflictingVersions
            || app.ProductCode is null || app.Identity != $"product:{app.ProductCode}:machine"
            || app.IdentityEvidence.Count(w => w.Kind == "registry" && w.View == "64") != 1
            || app.Architecture is not (null or "x64") ||
            System.Runtime.InteropServices.RuntimeInformation.OSArchitecture != System.Runtime.InteropServices.Architecture.X64) return null;
        var id = IndependentIdentityRules.Resolve(app).Proof?.NativePackageId;
        if (!Applies(id) || LocalId(app) is not { } arp
            || !arp.Equals($@"ARP\Machine\X64\{NativeCode(app)}", StringComparison.OrdinalIgnoreCase)) return null;
        return id switch
        {
            Git when app.InstallerType is "exe" or "inno" => Git,
            Bitwarden when app.InstallerType is "exe" or "nullsoft" &&
                NativeCode(app)!.Equals(BitwardenCode, StringComparison.OrdinalIgnoreCase) => Bitwarden,
            VirtualBox when app.InstallerType == "msi" && app.Architecture is null or "x64" => VirtualBox,
            _ => null
        };
    }

    internal static bool Allows(AppRow row)
    {
        var id = row.Catalog.Latest?.PackageId;
        if (!Applies(id)) return true;
        var app = row.Installed;
        return Candidate(app) == id && row.Catalog.NativeBinding is { ProviderId: "winget", BindIdentityEvidence: true } binding
            && binding.SourceId == ManifestResolver.PublicSourceId && binding.PackageId == id && binding.Binds(app)
            && row.Catalog.InstalledCopy?.UpdateAssessment?.DefaultRelease is { } target
            && DesktopReleases.Comparable(id!, target.Version, app.InstalledVersion)
            && NumericReleaseVersion.Compare(target.Version, app.InstalledVersion) == VersionRelation.Greater;
    }

    public static string? Notice(string? id) => id switch
    {
        "Notepad++.Notepad++" => "Save your files and close Notepad++.",
        Git => "Finish Git operations and close Git Bash.",
        Bitwarden => "Quit Bitwarden from the system tray.",
        VirtualBox => "Shut down your VMs and quit VirtualBox. Your network may briefly disconnect. Windows may need to restart.",
        _ => null
    };

    public static bool SameVirtualBox(MsiUpgradeIdentity? msi, InstalledApp app) =>
        msi is { Scope: "machine", Architecture: "x64" } && msi.Version == app.InstalledVersion
        && msi.Name == app.Name && msi.Publisher == app.Publisher
        && msi.ProductCode.Equals(app.ProductCode, StringComparison.OrdinalIgnoreCase)
        && msi.UpgradeCode.Equals(VirtualBoxFamily, StringComparison.OrdinalIgnoreCase);
}
