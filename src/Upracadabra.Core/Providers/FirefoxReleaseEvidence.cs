using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Inventory;

namespace Upracadabra.Core.Providers;

// Transient evidence for comparing a release. This is never an installation
// receipt. Existing full-installer approvals have a separate, narrower policy.
public sealed record FirefoxReleaseEvidence(string Installation, string ExecutableSha256)
{
    public const string Key = "Mozilla Firefox";
    public static readonly Uri Guide = new("https://support.mozilla.org/en-US/kb/update-firefox-latest-release");

    public bool Matches(InstalledApp app) => Registration(app) is not null && FirefoxVendorPolicy.Hash256(ExecutableSha256)
        && Installation == UpdatePlanningRequest.Fingerprint(app);

    public static bool HasKey(InstalledApp app) =>
        app.IdentityEvidence.Any(w => w.Kind == "registry" && w.Key.Equals(Key, StringComparison.OrdinalIgnoreCase));

    public static InstalledIdentityEvidence? Registration(InstalledApp app)
    {
        if (app is not { Name: "Mozilla Firefox (x64 en-US)", Publisher: "Mozilla", Scope: "machine",
                PackageFamilyName: null, Architecture: null or "x64", Channel: null or "", InstallerType: null or "exe",
                InstanceCorrelation: null, ConflictingVersions: false, IdentityEvidenceIncomplete: false }
            || app.ObservedChannels.Any(c => c != "") || !FirefoxVendorPolicy.ValidVersion(app.InstalledVersion)
            || app.ObservedVersions.Any(v => v != app.InstalledVersion)
            || !Key.Equals(app.ProductCode, StringComparison.OrdinalIgnoreCase)
            || app.IdentityEvidence.Count is < 1 or > 2
            || app.UniqueRegistration() is not { View: "64", Key: Key, PayloadRoot.Length: > 0 } witness
            || app.IdentityEvidence.Any(w => !w.IsBounded || w.Publisher != app.Publisher || w.Scope != app.Scope
                || w.Name != app.Name || w.Version != app.InstalledVersion || w.Architecture is not (null or "x64")))
            return null;
        var others = app.IdentityEvidence.Where(w => w.Kind != "registry").ToArray();
        const string arp = @"ARP\Machine\X64\" + Key;
        if (others.Length == 0) return app.CatalogPackageId is null ? witness : null;
        return others is [{ Kind: "winget-arp", Key: arp }] &&
            arp.Equals(app.CatalogPackageId, StringComparison.OrdinalIgnoreCase) ? witness : null;
    }
}
