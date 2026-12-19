using System.Runtime.InteropServices;
using Microsoft.Win32;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Store;

namespace Upracadabra.Platform.Windows;

// Read-only, per-scan display associations. Every member keeps its own comparison,
// Store identity, installed version and action policy.
public sealed class WindowsInventoryGroups
{
    private readonly Func<string, string[]?> current;
    private readonly Func<string, string?> registeredRoot;
    private readonly Func<string, string?> displayIcon;
    private readonly string localData;

    public WindowsInventoryGroups() : this(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)) { }
    internal WindowsInventoryGroups(string localData) : this(CurrentNames, CopilotOwnerCollector.TryRegisteredRoot, ReadIcon, localData) { }
    internal WindowsInventoryGroups(Func<string, string[]?> current, Func<string, string?> registeredRoot,
        Func<string, string?> displayIcon, string localData) =>
        (this.current, this.registeredRoot, this.displayIcon, this.localData) = (current, registeredRoot, displayIcon, localData);

    public IReadOnlyList<InventoryLink> Find(IReadOnlyDictionary<string, InstalledApp> apps, CancellationToken token)
    {
        var links = new List<InventoryLink>();
        var desktop = apps.Where(x => x.Value.PackageFamilyName is null).ToArray();
        foreach (var family in apps.Where(x => !string.IsNullOrEmpty(x.Value.PackageFamilyName))
                     .GroupBy(x => x.Value.PackageFamilyName!, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var members = family.ToArray();
            var local = members.Where(x => x.Value.IdentityEvidence.Any(w => w.Kind == "msix")).ToArray();
            if (local.Length != 1 || members.Length > 2) continue;
            var (key, app) = local[0];
            if (!TryPackage(app, out var package) || app.Scope != "user" || package.Kind != "msix"
                || package.Scope != "user" || string.IsNullOrEmpty(package.PublisherIdentity)) continue;
            var rule = ComponentRule.For(package);
            if (members.Length == 1 && rule is null) continue;
            try
            {
                // A full-name query must independently confirm exactly this package.
                // Frameworks, side-by-side copies, resource packs and ambiguous reads
                // cannot be collapsed just because one version is greater.
                if (current(package.Key) is not [var only] || !Same(only, package.FullName)) continue;
                if (members.Length == 2)
                {
                    var (otherKey, other) = members.Single(x => x.Key != key);
                    if (other.Scope is null or "user" && other.IdentityEvidence.Count == 1
                        && TryPackage(other, out var older) && older.Kind == "winget-msix"
                        && older.FullName!.Split('_')[2] == package.Architecture
                        && Version.Parse(older.Version!) < Version.Parse(package.Version!))
                        links.Add(new(key, otherKey, true));
                    continue;
                }
                if (rule is null || LocalPath(registeredRoot(only)) is not { } root) continue;
                var owners = desktop.Where(x => rule.Candidate(x.Value)).Take(2).ToArray();
                if (owners.Length == 1 && MatchesOwner(owners[0].Value, app, rule, root))
                    links.Add(new(owners[0].Key, key, false));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                System.Security.SecurityException or ArgumentException or InvalidOperationException)
            { /* Optional ownership evidence unavailable. Retain the separate row. */ }
        }
        return links;
    }

    private static bool Same(string? left, string? right) =>
        left is not null && left.Equals(right, StringComparison.OrdinalIgnoreCase);

    private static bool TryPackage(InstalledApp app, out InstalledIdentityEvidence package)
    {
        package = null!;
        if (!StorePreferencePolicy.IsFamily(app.PackageFamilyName) || app.IdentityEvidenceIncomplete
            || app.HasConflictingKnownChannels || app.ConflictingVersions
            || app.InstanceCorrelation is not null || app.ProductCode is not null || app.InstallerType != "msix"
            || app.Channel is not (null or "") || app.ObservedChannels.Any(c => c != "")
            || app.ObservedVersions.Any(v => v != app.InstalledVersion)
            || app.IdentityEvidence.Count is < 1 or > 2
            || !Version.TryParse(app.InstalledVersion, out var version) || version.Revision < 0
            || version.ToString() != app.InstalledVersion) return false;
        var proof = app.IdentityEvidence.FirstOrDefault(w => w.Kind == "msix") ?? app.IdentityEvidence[0];
        if (proof.FullName?.Split('_') is not [var name, var build, var arch, "", var publisher]
            || name.Length == 0 || publisher.Length != 13 || arch is not ("neutral" or "x86" or "x64" or "arm" or "arm64")
            || proof.FullName.IndexOfAny(['\\','/',':','\0']) >= 0
            || !Same(app.PackageFamilyName, name + "_" + publisher) || build != app.InstalledVersion
            || app.Architecture is not null && app.Architecture != arch
            || app.IdentityEvidence.Select(w => w.Kind).Distinct().Count() != app.IdentityEvidence.Count) return false;
        foreach (var w in app.IdentityEvidence)
        {
            if (!Same(w.FullName, proof.FullName) || w.Version != build) return false;
            if (w.Kind == "msix")
            {
                if (w.Name != name || w.Architecture != arch || !Same(w.Key, app.PackageFamilyName)) return false;
            }
            else if (w.Kind != "winget-msix" || w.Scope is not ("unknown" or "user")
                     || !Same(w.Key, @"MSIX\" + proof.FullName) || w.Key != app.CatalogPackageId) return false;
        }
        package = proof;
        return true;
    }

    // Exact package families and reviewed desktop registration keys. Similar
    // names, a shared Program Files directory or a common publisher never suffice.
    private sealed record ComponentRule(string Key, string Publisher, string Scope, string View)
    {
        public bool Candidate(InstalledApp owner) => owner.Scope == Scope && owner.Publisher == Publisher &&
            (Key == "PowerToys" ? PowerToysStore.IsSupported(owner)
                : owner.IdentityEvidence.Any(w => w.Kind == "registry" && Same(w.Key, Key)));

        public static ComponentRule? For(InstalledIdentityEvidence package)
        {
            const string ms = "Microsoft Corporation";
            if (package.PublisherIdentity == "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US"
                && package.Key == package.Name + "_8wekyb3d8bbwe" && package.Architecture == "neutral")
                return package.Name switch
                {
                    "Microsoft.MicrosoftEdge.Stable" => new("Microsoft Edge", ms, "machine", "32"),
                    "Microsoft.MicrosoftOfficeHub" => new("Microsoft Copilot", ms, "machine", "32"),
                    "Microsoft.OneDriveSync" => new("OneDriveSetup.exe", ms, "machine", "64"),
                    "Microsoft.OneDrive.Photos" => new("ODPhotosOneDriveSetup.exe", ms, "machine", "64"),
                    "Microsoft.VisualStudioCodeInsiders" => new("{217B4C08-948D-4276-BFBB-BEE930AE5A2C}_is1", ms, "user", "64"),
                    "Microsoft.PowerToys.FileLocksmithContextMenu" or "Microsoft.PowerToys.ImageResizerContextMenu"
                        or "Microsoft.PowerToys.PowerRenameContextMenu" or "Microsoft.PowerToys.SparseApp"
                        => new("PowerToys", ms, "user", "64"),
                    _ => null
                };
            return package.Key switch
            {
                "AdobeAcrobatDCCoreApp_33qsgwvbcw8mw" when package.Architecture == "x64"
                    && package.PublisherIdentity!.StartsWith("CN=Adobe Inc., OU=Acrobat DC, O=Adobe Inc.,", StringComparison.Ordinal)
                    => new("{AC76BA86-1033-FFFF-7760-BC15014EA700}", "Adobe", "machine", "64"),
                "NotepadPlusPlus_2247w0b46hfww" when package.PublisherIdentity!.Contains("O=\"NOTEPAD++\",", StringComparison.Ordinal)
                    => new("Notepad++", "Notepad++ Team", "machine", "64"),
                "BDContextualMenu_7qwbqpv1971w8" when package.PublisherIdentity!.StartsWith("CN=Bitdefender SRL,", StringComparison.Ordinal)
                    => new("Bitdefender App", "Bitdefender", "machine", "64"),
                _ => null
            };
        }
    }

    private bool MatchesOwner(InstalledApp owner, InstalledApp component, ComponentRule rule, string root)
    {
        var keys = owner.IdentityEvidence.Where(w => w.Kind == "registry").ToArray();
        var key = keys.SingleOrDefault(w => w.View == rule.View);
        if (key is null || key.Scope != rule.Scope || key.Name != owner.Name || key.Publisher != owner.Publisher
            || owner.IdentityEvidenceIncomplete || owner.InstanceCorrelation is not null || owner.HasConflictingKnownChannels
            || owner.Channel is not (null or "") || owner.ObservedChannels.Any(c => c != "")
            || owner.IdentityEvidence.Any(w => w.Scope != rule.Scope || w.Publisher != owner.Publisher || w.Name != owner.Name)
            || keys.Length > 1 && !(keys.Length == 2 && owner.Scope == "user" &&
                (keys[0] with { View = keys[1].View }) == keys[1] && keys[0].View != keys[1].View)
            || rule.Key != "PowerToys" && !Same(key.Key, rule.Key)
            || !Same(owner.ProductCode, key.Key)
            || !Same(owner.CatalogPackageId, $@"ARP\{rule.Scope}\{(rule.View == "64" ? "X64" : "X86")}\{key.Key}")
            || !owner.IdentityEvidence.Any(w => w.Kind == "winget-arp" && w.Key == owner.CatalogPackageId)) return false;
        if (rule.Key == "Bitdefender App")
            return owner.Name == "Bitdefender" && key.Version == "" && owner.ObservedVersions.All(v => v is "" or "Unknown")
                && Same(root, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "Bitdefender", "Bitdefender Security App"));
        if (owner.ConflictingVersions || string.IsNullOrWhiteSpace(owner.InstalledVersion)
            || owner.IdentityEvidence.Any(w => w.Version != owner.InstalledVersion)) return false;
        var folder = LocalPath(key.PayloadRoot);
        switch (rule.Key)
        {
            case "PowerToys":
                return owner.InstalledVersion == component.InstalledVersion && LocalPath(localData) is { } data
                    && Same(root, Path.Combine(data, "PowerToys", "WinUI3Apps"));
            case "Microsoft Copilot":
                return owner.Name == "Copilot" && owner.InstalledVersion == component.InstalledVersion && Same(root, folder);
            case "Microsoft Edge":
                return owner.Name == rule.Key && Same(root, folder);
            case "Notepad++":
                return Same(Path.Combine(Path.GetDirectoryName(root) ?? "", "notepad++.exe"), displayIcon(rule.Key))
                    && Same(Path.GetFileName(root), "contextMenu");
            case "OneDriveSetup.exe":
                return Same(Path.GetFileName(root), owner.InstalledVersion)
                    && Same(Path.Combine(root, "OneDriveSetup.exe"), displayIcon(rule.Key));
            case "ODPhotosOneDriveSetup.exe":
                return Version.TryParse(owner.InstalledVersion, out var photos) && photos.ToString() == component.InstalledVersion
                    && Same(Path.Combine(root, "OneDrive.App.exe"), displayIcon(rule.Key));
            default:
                if (component.PackageFamilyName!.StartsWith("AdobeAcrobatDCCoreApp_", StringComparison.OrdinalIgnoreCase))
                    return Same(root, folder);
                var parent = Path.GetDirectoryName(root);
                return parent is not null && Same(Path.GetFileName(root), "appx")
                    && Same(Path.GetDirectoryName(parent), folder) && Path.GetFileName(parent) is { Length: 10 } hash
                    && hash.All(char.IsAsciiHexDigit);
        }
    }

    private static string? LocalPath(string? value)
    {
        if (value is not { Length: >= 4 and <= 512 } || !char.IsAsciiLetter(value[0]) || value[1..3] != @":\"
            || value.Any(char.IsControl) || value.Contains('/') || value[3..].Contains(':')) return null;
        var path = value.TrimEnd('\\');
        return Same(Path.GetFullPath(path), path) ? path : null;
    }

    private static string? ReadIcon(string key)
    {
        // Read the path as text. Never resolve shell icons or execute registry commands.
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var registration = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + key,
            RegistryKeyPermissionCheck.ReadSubTree, System.Security.AccessControl.RegistryRights.QueryValues);
        if (registration?.GetValue("DisplayIcon", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string icon
            || icon.Length > 540) return null;
        var comma = icon.LastIndexOf(',');
        if (comma > 0 && int.TryParse(icon[(comma+1)..], out _)) icon = icon[..comma];
        return LocalPath(icon.Trim('"'));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string family, ref uint count,
        [Out] IntPtr[]? names, ref uint length, IntPtr buffer);

    private static string[]? CurrentNames(string family)
    {
        // Only a single full name can qualify. Refuse changes between the
        // sizing and data calls, including a new side-by-side registration.
        uint count = 0, length = 0;
        if (GetPackagesByPackageFamily(family, ref count, null, ref length, IntPtr.Zero) != 122
            || count != 1 || length is < 2 or > 513) return null;
        var buffer = Marshal.AllocHGlobal(checked((int)length * sizeof(char)));
        try
        {
            var names = new IntPtr[1];
            var capacity = length;
            if (GetPackagesByPackageFamily(family, ref count, names, ref length, buffer) != 0
                || count != 1 || names[0] != buffer || length != capacity) return null;
            return [Marshal.PtrToStringUni(buffer, (int)length - 1)];
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
}
