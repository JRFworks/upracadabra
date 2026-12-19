using Microsoft.Win32;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;

namespace Upracadabra.Platform.Windows;

/// <summary>Exact machine registrations and installed-context MSI information only. No installer operations.</summary>
public sealed class VCRuntimeServicingReader(IMsiFamilyApi? productInfo = null)
{
    private readonly IMsiFamilyApi msi = productInfo ?? new WindowsMsiFamilyApi();
    public InstalledServicingAssessment? Read(InstalledApp app, string source, string package, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!VCRuntimeServicingPolicy.MayApply(app, source, package)) return null;
        var witnesses = app.IdentityEvidence.Where(x => x.Kind == "registry").ToArray();
        if (witnesses.Length != 1 || witnesses[0].View is not ("32" or "64")
            || !Guid.TryParse(app.ProductCode, out var owner) || !Guid.TryParse(witnesses[0].Key, out var keyCode) || owner != keyCode) return null;
        var code = owner.ToString("B").ToUpperInvariant();
        using var registrationRoot = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,
            witnesses[0].View == "32" ? RegistryView.Registry32 : RegistryView.Registry64);
        using var bundle = registrationRoot.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + code, false);
        if (bundle is null || ReadText(bundle, "DisplayName") != app.Name || ReadText(bundle, "DisplayVersion") != app.InstalledVersion
            || ReadText(bundle, "Publisher") != app.Publisher || bundle.GetValue("SystemComponent") is int hidden && hidden == 1) return null;
        if (bundle.GetValue("BundleUpgradeCode") is not string[] upgrades || upgrades.Length != 1) return null;
        var architecture = VCRuntimeServicingPolicy.ArchitectureFor(source, package)!;
        var components = new List<InstalledServicingComponent>();
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        foreach (var role in new[] { "Minimum", "Additional" })
        {
            token.ThrowIfCancellationRequested();
            var provider = $"Microsoft.VS.VC_Runtime{role}VSU_{(architecture == "x64" ? "amd64" : "x86")},v14";
            using var entry = machine.OpenSubKey(@"SOFTWARE\Classes\Installer\Dependencies\" + provider, false);
            if (entry is null || !Guid.TryParse(ReadText(entry, ""), out var componentCode)) return null;
            using var dependent = entry.OpenSubKey(@"Dependents\" + code, false);
            if (dependent is null) return null;
            var product = componentCode.ToString("B").ToUpperInvariant();
            string? Query(string property) { token.ThrowIfCancellationRequested(); return msi.ProductProperty(product, property); }
            var state = Query("State");
            if (state != "5") return null;
            components.Add(new(provider, product, ReadText(entry, "Version"), Query("VersionString") ?? "",
                Query("InstalledProductName") ?? "", Query("Publisher") ?? "", "machine", 5, true));
        }
        token.ThrowIfCancellationRequested();
        return new(VCRuntimeServicingPolicy.RuleId, UpdatePlanningRequest.Fingerprint(app), source, package, code,
            ReadText(bundle, "BundleProviderKey"), ReadText(bundle, "BundleVersion"), upgrades[0], architecture, DateTimeOffset.UtcNow)
            { Components = components };
    }
    private static string ReadText(RegistryKey key, string name) =>
        key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string text && text.Length <= 512 ? text : "";
}
