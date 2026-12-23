namespace Upracadabra.Core.Inventory;

// Hints for unmatched registrations only. They never replace a package,
// suppress a version check, authorize an installer or group installations.
public sealed partial record InstalledComponent
{
    public bool IsHardware { get; private init; }
    public Uri? SupportPage { get; private init; }

    private static readonly Uri ArmouryGuide = new("https://www.asus.com/global/support/faq/1055115/");
    private static readonly Uri BlackmagicSupport = new("https://www.blackmagicdesign.com/support/family/professional-cameras");
    private static readonly Uri SdkSupport = new("https://learn.microsoft.com/en-us/windows/apps/windows-sdk/downloads");

    private static InstalledComponent? DesktopComponent(InstalledApp app)
    {
        if (app is not { Scope: "machine", InstallerType: "exe" or "msi", ProductCode: { } product } ||
            app.InstanceCorrelation is not null || app.Channel is not (null or "") || app.ObservedChannels.Any(c => c != "") ||
            !Version.TryParse(app.InstalledVersion, out _) || app.ObservedVersions.Any(v => v != app.InstalledVersion) ||
            app.UniqueRegistration() is not { View: "32" or "64" } key || app.IdentityEvidence.Count != 2 ||
            !product.Equals(key.Key, StringComparison.OrdinalIgnoreCase) ||
            app.IdentityEvidence.Any(w => !w.IsBounded || w.Scope != "machine" || w.Publisher != app.Publisher || w.Name != app.Name))
            return null;
        var arp = $@"ARP\Machine\{(key.View == "64" ? "X64" : "X86")}\{key.Key}";
        if (!app.IdentityEvidence.Any(w => w.Kind == "winget-arp" && w.Key == app.CatalogPackageId &&
            w.Key.Equals(arp, StringComparison.OrdinalIgnoreCase))) return null;

        if (app is { Name: "Mozilla Maintenance Service", Publisher: "Mozilla", InstallerType: "exe" }
            && key.Key == "MozillaMaintenanceService")
            return new(app.Name, "Mozilla service", "Helps Mozilla apps install updates. Check for updates in the Mozilla app you use.");

        if (app is { Publisher: "NVIDIA Corporation", InstallerType: "exe" } && key.View == "64" &&
            key.Key.Length > 38 && Guid.TryParseExact(key.Key[..38], "B", out var bundle) && bundle != Guid.Empty &&
            (key.Key[38..] == "_Display.Driver" && app.Name == "NVIDIA Graphics Driver " + app.InstalledVersion ||
             key.Key[38..] == "_HDAudio.Driver" && app.Name == "NVIDIA HD Audio Driver " + app.InstalledVersion))
            return Hardware(app, "Check Drivers in the NVIDIA app for a package compatible with your graphics card.");

        if (!Guid.TryParseExact(product, "B", out var guid) || guid == Guid.Empty) return null;
        if (app.Publisher == "ASUS" || string.Equals(app.Publisher, "ASUSTeK Computer Inc.", StringComparison.OrdinalIgnoreCase))
        {
            if ((app.InstallerType, key.View, app.Name) is
                ("msi", "64", "ARMOURY CRATE Lite Service" or "ROG Live Service" or "AURA lighting effect add-on x64" or "ROGFontInstaller") or
                ("msi", "32", "AURA lighting effect add-on") or
                ("exe", "32", "ASUS Framework Service" or "AURA Service" or "GameSDK Service"))
                return new(app.Name, "ASUS component", "In Armoury Crate, open Settings and check Update Center for this component.")
                    { SupportPage = ArmouryGuide };
        }
        return (app.InstallerType, key.View, app.Name, app.Publisher) switch
        {
            ("msi", "64", "Microsoft Teams Meeting Add-in for Microsoft Office", "Microsoft") =>
                new(app.Name, "Teams add-in", "Adds Teams meetings to Outlook. Check Microsoft Teams for updates."),
            ("msi", "64", "Blackmagic RAW Common Components", "Blackmagic Design") =>
                new(app.Name, "Blackmagic RAW", "Shared files for Blackmagic RAW. Search for Blackmagic RAW in the Support Center.")
                    { SupportPage = BlackmagicSupport },
            ("msi", "32", "Windows SDK AddOn", "Microsoft Corporation") =>
                new(app.Name, "SDK component", "Check the Windows SDK installation that uses this add-on.")
                    { SupportPage = SdkSupport },
            ("exe", "32", "Realtek Audio Driver", "Realtek Semiconductor Corp.") or
            ("exe", "32", "Realtek Ethernet Controller Driver", "Realtek") or
            ("exe", "32", "Intel(R) Chipset Device Software", "Intel(R) Corporation") or
            ("exe", "64", "Intel(R) Management Engine Components", "Intel Corporation") =>
                Hardware(app, "Check optional driver updates in Windows Update or visit your PC manufacturer’s support site.") with { UsesWindowsUpdate = true },
            _ => null
        };
    }

    private static InstalledComponent Hardware(InstalledApp app, string detail) =>
        new(app.Name, "Device software", detail) { IsHardware = true };

    // Framework packages can appear in the installed WinGet catalog without
    // a current-user Store registration. Validate the full package name
    // including its version, architecture and publisher ID. This is only a
    // description of the framework, never evidence of Store ownership.
    private static InstalledComponent? SharedFramework(InstalledApp app, InstalledIdentityEvidence registration)
    {
        if (!registration.IsBounded || registration.FullName is not { } full || app.InstanceCorrelation is not null ||
            app.ObservedVersions.Any(value => value != app.InstalledVersion) ||
            registration.Scope is not ("unknown" or "user") || app.Scope is not (null or "user") ||
            registration.Scope != (app.Scope ?? "unknown") || registration.Name != app.Name || registration.Publisher != app.Publisher ||
            registration.Key != app.CatalogPackageId || !registration.Key.Equals(@"MSIX\" + full, StringComparison.OrdinalIgnoreCase) ||
            full.Split('_') is not [var name, var version, var architecture, "", "8wekyb3d8bbwe"] ||
            architecture is not ("x86" or "x64" or "arm64") || app.Architecture is not null && app.Architecture != architecture ||
            registration.Architecture is not null && registration.Architecture != architecture ||
            version != app.InstalledVersion || !Version.TryParse(version, out var build) || build.Revision < 0 ||
            !string.Equals(app.PackageFamilyName, name + "_8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase))
            return null;
        const string teams = "Microsoft.Teams.SlimCoreVdiFwk.win-x64.";
        if (name.StartsWith(teams, StringComparison.Ordinal) &&
            architecture == "x64" &&
            Version.TryParse(name[teams.Length..], out var series) && series is { Major: >= 2024 and <= 2099, Minor: <= 99, Build: -1 } && series.ToString() == name[teams.Length..])
            return new(app.Name, "Teams runtime", "Teams uses this runtime for calls in virtual desktops. Several versions can coexist.");
        return name switch
        {
            "Microsoft.NET.Native.Framework.2.2" or "Microsoft.Services.Store.Engagement" =>
                new(app.Name, "App framework", "Shared by Windows apps. Check the Microsoft Store for updates to the apps that use it."),
            "Microsoft.WinML.Intel.OpenVINO.EP.Framework.2" or "Microsoft.WinML.NVIDIA.TRT-RTX.EP.Framework.2" =>
                new(app.Name, "Windows ML", "Apps use this Windows ML component to run models on supported hardware."),
            _ => null
        };
    }
}
