using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Inventory;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using static Upracadabra.Core.Providers.DesktopProductIndex;

namespace Upracadabra.Core.AppUpdates;

public static partial class AppUpdateGuards
{
    // Only the tested stable NSIS x64 upgrade qualifies for this shortcut.
    // Other releases retain normal interactive review. Never execute a URL
    // or supply switches from the independent manifest.
    public static bool IsReviewedNotepadUpgrade(InstalledApp app, ReleaseMetadata release, string? architecture, string yaml)
    {
        if (release is not { SourceId: ManifestResolver.PublicSourceId, PackageId: "Notepad++.Notepad++",
                Version: "8.9.9.1", Channel: "" } || architecture != "x64"
            || app is not { Publisher: "Notepad++ Team", Name: "Notepad++ (64-bit x64)", Scope: "machine",
                InstalledVersion: "8.9.9", Architecture: null or "x64", InstallerType: "exe" or "nullsoft",
                ProductCode: "Notepad++", PackageFamilyName: null, Channel: "" }
            || !string.Equals(app.CatalogPackageId, @"ARP\Machine\X64\Notepad++", StringComparison.OrdinalIgnoreCase)
            || IndependentIdentityRules.Resolve(app).Proof?.NativePackageId != release.PackageId
            || !app.IdentityEvidence.Any(w => w is { Kind: "registry", View: "64", Key: "Notepad++", Scope: "machine" }
                && w.Name == app.Name && w.Publisher == app.Publisher && w.Version == app.InstalledVersion)
            || NativeManifestFingerprint(release, yaml) is null) return false;
        try
        {
            var root = ReadManifest(release, yaml);
            if (root is null || root.Children.ContainsKey(new YamlScalarNode("InstallerSwitches"))) return false;
            var matching = Installers(root).Where(i => Scalar(i, "Architecture") == "x64" &&
                Inherited(i, root, "InstallerType", "") == "nullsoft").ToArray();
            return matching is [var selected]
                && !selected.Children.ContainsKey(new YamlScalarNode("InstallerSwitches"))
                && Inherited(selected, root, "Scope", "") == "machine"
                && Inherited(selected, root, "UpgradeBehavior", "") == "install"
                && Inherited(selected, root, "ElevationRequirement", "") == "elevatesSelf"
                && Inherited(selected, root, "InstallerLocale", "") == ""
                && Identifiers(selected, root, "ProductCode") is ["Notepad++"]
                && Scalar(selected, "InstallerUrl") == "https://github.com/notepad-plus-plus/notepad-plus-plus/releases/download/v8.9.9.1/npp.8.9.9.1.Installer.x64.exe"
                && Scalar(selected, "InstallerSha256").Equals(
                    "CE3267F5C4E7E42F847E00F4B20234DA6150647203033CDDE34A69593EFC3152", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is YamlException or ArgumentException or InvalidOperationException) { return false; }
    }

    // Additional admission for the three silent upgrades. The manifest is
    // evidence only. WinGet owns download, hash enforcement and execution.
    public static bool ReviewedDesktopInstaller(ReleaseMetadata release, string yaml)
    {
        try
        {
            if (!DesktopUpgrade.Applies(release.PackageId) || release.Channel != "" ||
                !NumericReleaseVersion.TryParse(release.Version, false, out var parts) ||
                NativeManifestFingerprint(release, yaml) is null || ReadManifest(release, yaml) is not { } root)
                return false;
            var type = release.PackageId switch { Git => "inno", Bitwarden => "nullsoft", _ => "exe" };
            var options = Installers(root).Where(i => Scalar(i, "Architecture") == "x64" &&
                Inherited(i, root, "Scope", "") == "machine" && Inherited(i, root, "InstallerType", "") == type).ToArray();
            if (options is not [var selected] || Inherited(selected, root, "UpgradeBehavior", "") != "install"
                || parts.Length != 3 && !(release.PackageId == Git && parts.Length == 4)) return false;
            static YamlNode? Node(YamlMappingNode obj, string key) =>
                obj.Children.TryGetValue(new YamlScalarNode(key), out var node) ? node : null;
            var global = Node(root, "InstallerSwitches");
            var local = Node(selected, "InstallerSwitches");
            if (global is not null && local is not null || (global ?? local) is not YamlMappingNode switches) return false;
            bool Only(params string[] keys) => switches.Children.Keys.All(k => k is YamlScalarNode name &&
                keys.Contains(name.Value, StringComparer.Ordinal) && switches.Children[k] is YamlScalarNode);
            var url = Scalar(selected, "InstallerUrl");
            var version = release.Version;
            switch (release.PackageId)
            {
                case Git:
                    var tag = string.Join(".", version.Split('.').Take(3)) + ".windows." +
                        (parts.Length == 3 ? "1" : version.Split('.')[3]);
                    return url == $"https://github.com/git-for-windows/git/releases/download/v{tag}/Git-{version}-64-bit.exe"
                        && Only("Silent", "SilentWithProgress")
                        && Scalar(switches, "Silent") == "/SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART"
                        && Scalar(switches, "SilentWithProgress") == "/SP- /SILENT /SUPPRESSMSGBOXES /NORESTART";
                case Bitwarden:
                    var prefix = $"https://github.com/bitwarden/clients/releases/download/desktop-v{version}/";
                    return (url == prefix + $"bit-Bitwarden-Installer-{version}.exe" || url == prefix + $"Bitwarden-Installer-{version}.exe")
                        && Identifiers(selected, root, "ProductCode") is [var code] && code == BitwardenCode
                        && Only("Upgrade", "Custom") && Scalar(switches, "Upgrade") == "--updated"
                        && Scalar(switches, "Custom") == "/allusers";
                case VirtualBox:
                    var start = $"https://download.virtualbox.org/virtualbox/{version}/VirtualBox-{version}-";
                    const string end = "-Win.exe";
                    return url.StartsWith(start, StringComparison.Ordinal) && url.EndsWith(end, StringComparison.Ordinal)
                        && url.Length > start.Length + end.Length && url[start.Length..^end.Length].All(char.IsAsciiDigit)
                        && Identifiers(selected, root, "UpgradeCode") is [DesktopUpgrade.VirtualBoxFamily]
                        && Only("Silent", "SilentWithProgress", "InstallLocation", "Custom")
                        && Scalar(switches, "Silent") == "--silent" && Scalar(switches, "SilentWithProgress") == "--silent"
                        && Scalar(switches, "Custom") == "-msiparams REBOOT=ReallySuppress"
                        && Scalar(switches, "InstallLocation") == "--msiparams \"INSTALLDIR=\"<INSTALLPATH>\"\"";
            }
            return false;
        }
        catch (Exception e) when (e is YamlException or ArgumentException or InvalidOperationException) { return false; }
    }
}
