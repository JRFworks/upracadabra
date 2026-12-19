using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
using Microsoft.Win32;

namespace Upracadabra.Platform.Windows.AppUpdates;

public interface INativeProductIdentityGuard
{
    Task ValidateAsync(InstalledApp expected, string nativePackageId, CancellationToken cancellationToken);
}

public sealed class NativeProductIdentityGuard : INativeProductIdentityGuard
{
    private static readonly ProviderWorkLimiter Work = new(1);
    private readonly Func<InstalledApp, CancellationToken, Task<IReadOnlyList<InstalledIdentityEvidence>>> read;
    public NativeProductIdentityGuard(Func<InstalledApp, CancellationToken, Task<IReadOnlyList<InstalledIdentityEvidence>>>? read = null)
        => this.read = read ?? ReadWindowsAsync;
    public async Task ValidateAsync(InstalledApp expected, string nativePackageId, CancellationToken cancellationToken)
    {
        var witnesses = await Work.InvokeAsync(ct => read(expected, ct), cancellationToken, TimeSpan.FromSeconds(15), TimeProvider.System);
        cancellationToken.ThrowIfCancellationRequested();
        if (expected.InstanceCorrelation is { } correlation
            && (!correlation.IsBounded || CopilotOwnerCollector.TryRead(correlation.OfficeHubFullName, cancellationToken) != correlation))
            throw new InvalidOperationException("Installed alias ownership changed. Refresh and review again.");
        var fresh = expected with { IdentityEvidence = witnesses };
        if (IndependentIdentityRules.ConflictsWithNative(fresh, nativePackageId)
            || expected.IdentityEvidence.Any(x => !witnesses.Contains(x))
            || (Upracadabra.Core.AppUpdates.DesktopUpgrade.Applies(nativePackageId)
                || expected.IdentityEvidence.Any(x => x.Kind is "winget-arp" or "winget-msix"))
                && witnesses.Any(x => !expected.IdentityEvidence.Contains(x))
            || witnesses.Any(x => x.Scope != expected.Scope
                && !(x.Kind == "winget-msix" && x.Scope == "unknown")
                && !(expected.InstanceCorrelation is not null && x.Kind == "msix" && x.Scope == "user")
                || x.Version != expected.InstalledVersion))
            throw new InvalidOperationException("Installed product identity changed or contradicts the native product. Refresh and review again.");
    }
    private static async Task<IReadOnlyList<InstalledIdentityEvidence>> ReadWindowsAsync(InstalledApp app, CancellationToken token)
    {
        using var nativeRead = Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.Enter();
        var witnesses = new List<InstalledIdentityEvidence>();
        var keys = app.IdentityEvidence.Where(x => x.Kind == "registry").Select(x => x.Key)
            .Concat(string.IsNullOrWhiteSpace(app.ProductCode) ? [] : new[] { app.ProductCode }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (keys.Length > 32 || keys.Any(x => x.Length > 512 || x.IndexOfAny(['\\', '/']) >= 0))
            throw new InvalidOperationException("Exact registration keys unavailable.");
        if (keys.Length > 0)
        {
            if (app.Scope is not ("user" or "machine")) throw new InvalidOperationException("Exact registration scope unavailable.");
            foreach (var keyName in keys)
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                token.ThrowIfCancellationRequested();
                using var root = RegistryKey.OpenBaseKey(app.Scope == "machine" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, view);
                using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + keyName, false);
                if (key is null) continue;
                string Text(string field) => key.GetValue(field, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
                if (RegistryInventoryParser.Parse(new(keyName, Text("DisplayName"), Text("DisplayVersion"), Text("Publisher"), app.Scope,
                    view == RegistryView.Registry32 ? "32" : "64", key.GetValue("SystemComponent") is int value && value == 1,
                    Text("InstallLocation"))) is { } parsed)
                {
                    if (parsed.IdentityEvidenceIncomplete) throw new InvalidOperationException("Registration evidence exceeds bounds.");
                    witnesses.AddRange(parsed.IdentityEvidence);
                }
            }
        }
        if (Guid.TryParse(app.ProductCode, out var code) && app.Scope == "machine")
        {
            var msi = await new MsiFamilyInventorySource().ReadAsync(token);
            if (!msi.Complete) throw new InvalidOperationException("Fresh MSI family evidence unavailable.");
            witnesses.AddRange(msi.Apps.Where(x => Guid.TryParse(x.ProductCode, out var actual) && actual == code).SelectMany(x => x.IdentityEvidence));
        }
        if (app.IdentityEvidence.Any(x => x.Kind == "msix"))
        {
            var count = 0;
            var families = app.IdentityEvidence.Where(x => x.Kind == "msix").Select(x => x.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var package in new global::Windows.Management.Deployment.PackageManager().FindPackagesForUser(""))
            {
                token.ThrowIfCancellationRequested();
                if (++count > 2048) throw new InvalidOperationException("Current-user package guard limit reached.");
                if (package.IsFramework || package.IsResourcePackage || !families.Contains(package.Id.FamilyName)) continue;
                var id = package.Id; var v = id.Version;
                var root = id.FamilyName is CopilotOwnerCollector.OfficeFamily or CopilotOwnerCollector.LegacyFamily
                    ? CopilotOwnerCollector.RegisteredRoot(id.FullName) : null;
                var owner = app.InstanceCorrelation;
                var office = owner is not null && id.FullName == owner.OfficeHubFullName;
                witnesses.Add(new("msix", id.FamilyName, id.Name, package.PublisherDisplayName, $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}", "user",
                    PublisherIdentity: id.Publisher, FullName: id.FullName, Architecture: id.Architecture.ToString().ToLowerInvariant(), PayloadRoot: root,
                    EntryPoint: office ? Path.Combine(owner!.OwnerRoot, "copilotapp_proxy.exe") : null,
                    EntryPointOwner: office ? "Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe!Microsoft.MicrosoftOfficeHub" : null));
            }
        }
        if (app.IdentityEvidence.Any(x => x.Kind is "winget-arp" or "winget-msix"))
        {
            var local = await new WinGetInventorySource().ReadAsync(token);
            if (!local.Complete) throw new InvalidOperationException("Fresh local catalog evidence unavailable.");
            foreach (var expected in app.IdentityEvidence.Where(x => x.Kind is "winget-arp" or "winget-msix"))
            {
                var matching = local.Apps.SelectMany(x => x.IdentityEvidence).Where(x => x.Kind == expected.Kind
                    && x.Key.Equals(expected.Key, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matching.Length != 1) throw new InvalidOperationException("Fresh local registration is missing or ambiguous.");
                witnesses.Add(matching[0]);
            }
        }
        return InstalledIdentityEvidence.Copy(witnesses.Distinct().ToArray());
    }
}
