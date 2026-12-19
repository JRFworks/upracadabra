using Microsoft.Win32;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Store;

namespace Upracadabra.Platform.Windows.Store;

/// <summary>Read-only current-user packages and predefined Store correlation. No agreements accepted.</summary>
public sealed class WindowsStoreRegistrationSource : IStoreRegistrationSource
{
    private readonly object gate = new();
    private readonly Func<CancellationToken, Task<IReadOnlyList<StoreDesktopRegistration>>> readDesktop;
    // The automatic per-app pass never opens a desktop catalog. A separate authorized
    // phase hands this reader a single immutable set of correlated registrations.
    public WindowsStoreRegistrationSource() : this(_ => Task.FromResult<IReadOnlyList<StoreDesktopRegistration>>([])) { }
    internal WindowsStoreRegistrationSource(Func<CancellationToken, Task<IReadOnlyList<StoreDesktopRegistration>>> read)
        => readDesktop = read;
    private Lazy<Task<IReadOnlyList<StoreDesktopRegistration>>>? desktop;
    public void Reset(CancellationToken cancellationToken)
    {
        lock (gate) desktop = new(() => readDesktop(cancellationToken), LazyThreadSafetyMode.ExecutionAndPublication);
    }
    public async Task<IReadOnlyList<StoreDesktopRegistration>> ReadDesktopAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested(); Task<IReadOnlyList<StoreDesktopRegistration>> task;
        lock (gate) { desktop ??= new(() => readDesktop(cancellationToken)); task = desktop.Value; }
        _ = task.ContinueWith(done => _ = done.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await task.WaitAsync(cancellationToken);
    }
    public Task<IReadOnlyList<StoreMsixRegistration>> ReadPackagesAsync(string family, CancellationToken cancellationToken) => Task.Run<IReadOnlyList<StoreMsixRegistration>>(() =>
    {
        if (!StorePreferencePolicy.IsFamily(family)) return [];
        var matches = new List<StoreMsixRegistration>();
        foreach (var package in new global::Windows.Management.Deployment.PackageManager().FindPackagesForUser("", family))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (package.IsFramework || package.IsResourcePackage || !string.Equals(package.Id.FamilyName, family, StringComparison.OrdinalIgnoreCase)) continue;
            var id = package.Id; var version = id.Version;
            string? publisher = null;
            try
            {
                if (package.SignatureKind == global::Windows.ApplicationModel.PackageSignatureKind.Store)
                    publisher = package.PublisherDisplayName;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidCastException)
            { /* Optional list matching must not disable the family check. */ }
            matches.Add(new(id.FamilyName, id.FullName, $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}",
                id.Architecture.ToString().ToLowerInvariant(), package.DisplayName, publisher));
        }
        return matches;
    }, cancellationToken);

    public Task<bool> IsRegistryCurrentAsync(InstalledApp app, CancellationToken token) => Task.Run(() =>
    {
        if (!Guid.TryParse(app.ProductCode, out var guid) || app.Scope is not ("user" or "machine")) return false;
        var retained = app.IdentityEvidence.Where(x => x.Kind == "registry").ToArray();
        if (retained.Length == 0) return false;
        var matches = new List<InstalledIdentityEvidence>();
        foreach (var scope in new[] { "user", "machine" })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        foreach (var format in new[] { "B", "D" })
        {
            token.ThrowIfCancellationRequested();
            using var root = RegistryKey.OpenBaseKey(scope == "user" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, view);
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + guid.ToString(format), writable: false);
            if (key is null) continue;
            if (scope != app.Scope || key.GetValue("SystemComponent") is int hidden && hidden == 1) return false;
            string Text(string field) => key.GetValue(field, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
            var parsed = RegistryInventoryParser.Parse(new(guid.ToString(format), Text("DisplayName"), Text("DisplayVersion"), Text("Publisher"), scope, view == RegistryView.Registry64 ? "64" : "32", false, Text("InstallLocation")));
            if (parsed is null || parsed.Publisher != app.Publisher || parsed.InstalledVersion != app.InstalledVersion || parsed.IdentityEvidenceIncomplete) return false;
            if (!retained.Any(w => w.Name == parsed.Name && w.PayloadRoot == parsed.IdentityEvidence[0].PayloadRoot)
                || matches.Any(w => w.View == parsed.IdentityEvidence[0].View)) return false;
            matches.AddRange(parsed.IdentityEvidence);
        }
        return matches.Count > 0 && retained.All(old => matches.Any(current => SameRegistryWitness(old, current)))
            && matches.Select(x => (x.Name, x.Publisher, x.Version, x.PayloadRoot)).Distinct().Count() == 1;
    }, token);

    // Registry enumeration preserves the original key casing. The recheck constructs
    // the same GUID in lower case. Compare only this field case-insensitively.
    internal static bool SameRegistryWitness(InstalledIdentityEvidence saved, InstalledIdentityEvidence live) =>
        saved.Kind == "registry" && (Guid.TryParseExact(saved.Key, "B", out _) || Guid.TryParseExact(saved.Key, "D", out _))
        && string.Equals(saved.Key, live.Key, StringComparison.OrdinalIgnoreCase)
        && saved with { Key = live.Key } == live;
}
