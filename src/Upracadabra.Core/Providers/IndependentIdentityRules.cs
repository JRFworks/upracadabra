using System.Text.RegularExpressions;
using Upracadabra.Core.Inventory;

namespace Upracadabra.Core.Providers;

public sealed record IndependentProductProof(string NativePackageId, string ReleaseChannel, bool ComparisonSupported, string Evidence);
public sealed record IndependentIdentityResult(IndependentProductProof? Proof, bool Ambiguous);

public static class IndependentIdentityRules
{
    public const string KeePassUpgradeCode = "{88785A72-3EAE-4F29-89E3-BC6B19BA9A5B}";
    public static IndependentIdentityResult Resolve(InstalledApp app)
    {
        if (app.IdentityEvidenceIncomplete || app.IdentityEvidence.Count > 32 || app.IdentityEvidence.Any(x => !x.IsBounded)
            || app.ObservedChannels.Concat(app.Channel is null ? [] : new[] { app.Channel }).Distinct(StringComparer.Ordinal).Count() > 1) return new(null, true);
        if (FirefoxReleaseEvidence.HasKey(app) && app.Publisher == "Mozilla")
        {
            if (FirefoxReleaseEvidence.Registration(app) is null) return new(null, true);
            var release = app.FirefoxRelease?.Matches(app) == true;
            return new(new("Mozilla.Firefox", "stable", release, release
                ? "Confirmed the signed Firefox executable, version and Release channel."
                : "Firefox registration found. The installed release channel is unconfirmed."), false);
        }
        var proofs = app.IdentityEvidence.Select(Match).OfType<IndependentProductProof>().ToArray();
        if (proofs.Length == 0) return new(DesktopProductIndex.Identify(app), false);
        // Preserve every witness. Conflicting raw versions/copies/products never pick a winner.
        if (app.ConflictingVersions || proofs.Select(x => (x.NativePackageId, x.ReleaseChannel)).Distinct().Count() != 1
            || app.IdentityEvidence.Any(x => x.Scope != app.Scope || x.Version != app.InstalledVersion)
            || app.IdentityEvidence.Any(x => x.Kind == "registry" && app.Identity != $"registry:{x.Scope}:{x.View}:{x.Key}"
                && !string.Equals(app.ProductCode, x.Key, StringComparison.OrdinalIgnoreCase))
            || proofs.Any(x => x.ComparisonSupported && app.Channel is not (null or "") && app.Channel != x.ReleaseChannel)
            || app.IdentityEvidence.Any(x => x.Kind == "msi" && (!Guid.TryParse(app.ProductCode, out var code) || !Guid.TryParse(x.Key, out var key) || code != key))
            || HasRegistryMsiConflict(app.IdentityEvidence)
            || app.IdentityEvidence.GroupBy(x => (x.Kind, x.Key, x.Scope, x.View)).Any(x => x.Distinct().Count() > 1)
            || app.IdentityEvidence.Where(x => x.Kind == "registry").Select(x => (x.Key, x.View)).Distinct().Count() > 1)
            return new(null, true);
        return new(proofs[0], false);
    }

    private static bool HasRegistryMsiConflict(IReadOnlyList<InstalledIdentityEvidence> witnesses)
    {
        foreach (var msi in witnesses.Where(x => x.Kind == "msi" && Match(x) is not null))
        {
            var product = Guid.Parse(msi.Key);
            if (witnesses.Any(registry => registry.Kind == "registry" && registry.Scope == msi.Scope
                && Guid.TryParse(registry.Key, out var registeredProduct) && registeredProduct == product
                && (registry.Name != msi.Name || registry.Publisher != msi.Publisher))) return true;
        }
        return false;
    }

    public static bool ConflictsWithNative(InstalledApp app, string packageId)
    {
        var identity = Resolve(app);
        return identity.Ambiguous || identity.Proof is { } proof && proof.NativePackageId != packageId;
    }

    public static ProviderBinding Bind(InstalledApp app, IndependentProductProof proof, MetadataMapping mapping) =>
        new(mapping.ProviderId, mapping.SourceId, mapping.PackageId, app.Channel, app.Identity, app.Scope, app.Architecture, app.ProductCode, app.PackageFamilyName)
        { InstalledVersion = app.InstalledVersion, ReleaseChannel = proof.ReleaseChannel, IndependentIdentity = true,
            ComparisonSupported = proof.ComparisonSupported, InstalledName = app.Name, InstalledPublisher = app.Publisher,
            IdentityEvidence = app.IdentityEvidence, ObservedChannels = app.ObservedChannels, InstanceCorrelation = app.InstanceCorrelation };

    private static IndependentProductProof? Match(InstalledIdentityEvidence witness)
    {
        if (witness.Kind == "registry" && witness.Key == "Notepad++" && witness.Scope == "machine" && witness.Publisher == "Notepad++ Team"
            && (witness.Name, witness.View) is ("Notepad++ (32-bit x86)", "32") or ("Notepad++ (64-bit x64)", "64") or ("Notepad++ (ARM 64-bit)", "64"))
            return new("Notepad++.Notepad++", "stable", true, "Exact Notepad++ machine registration, publisher and reviewed edition/view.");
        if (witness.Kind == "msi" && witness.Scope == "machine" && witness.ProductState == 5 && Guid.TryParse(witness.Key, out _)
            && Guid.TryParse(witness.UpgradeCode, out var family) && family == Guid.Parse(KeePassUpgradeCode)
            && witness.Name == "KeePassXC" && witness.Publisher == "KeePassXC Team")
            return new("KeePassXCTeam.KeePassXC", "stable", false, "Reviewed installed machine MSI family/name/publisher; installed channel unknown.");
        if (witness.Kind != "registry" || witness.Publisher != "Mozilla" || witness.Scope is not ("user" or "machine")) return null;
        var match = Regex.Match(witness.Key, @"\AMozilla Firefox (?<version>[0-9.]{1,64})(?<esr> ESR)? \((?<arch>x86|x64|AArch64) (?<locale>[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8}){0,3})\)\z", RegexOptions.CultureInvariant);
        if (!match.Success || match.Groups["version"].Value != witness.Version) return null;
        var esr = match.Groups["esr"].Success; var arch = match.Groups["arch"].Value;
        if (witness.View != (arch == "x86" ? "32" : "64")
            || witness.Name != $"Mozilla Firefox{(esr ? " ESR" : "")} ({arch} {match.Groups["locale"].Value})") return null;
        return new(esr ? "Mozilla.Firefox.ESR" : "Mozilla.Firefox", esr ? "esr" : "stable", esr,
            esr ? "Exact Firefox ESR registration, raw version, publisher, edition and locale." : "Exact Firefox registration; Release/Beta share branding, installed channel unknown.");
    }
}
