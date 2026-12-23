namespace Upracadabra.Core.Inventory;

// Display-only classifications. Retain the inventory identity, version and catalog outcome.
public sealed partial record InstalledComponent(string Title, string Owner, string Detail)
{
    public bool UsesWindowsUpdate { get; private init; }
    public static InstalledComponent? Identify(InstalledApp app)
    {
        if (app.IdentityEvidenceIncomplete || app.ConflictingVersions || app.HasConflictingKnownChannels ||
            string.IsNullOrWhiteSpace(app.InstalledVersion) || app.IdentityEvidence.Any(w => w.Version != app.InstalledVersion))
            return null;

        if (app is { InstallerType: "exe", Scope: "machine", Publisher: "Adobe Inc.", PackageFamilyName: null })
        {
            var key = app.Name switch
            {
                "Adobe Genuine Service" => "AdobeGenuineService",
                "UXP WebView Support" => "UXPW_" + app.InstalledVersion.Replace('.', '_'),
                _ => null
            };
            if (key is not null && key.Equals(app.ProductCode, StringComparison.OrdinalIgnoreCase)
                && app.IdentityEvidence.Count(w => w.Kind == "registry") == 1
                && app.IdentityEvidence.All(w => w.Scope == app.Scope && w.Publisher == app.Publisher && w.Name == app.Name &&
                    (w.Kind == "registry" && w.View == "32" && w.Key == key ||
                     w.Kind == "winget-arp" && w.Key == @"ARP\Machine\X86\" + key)))
                return new(app.Name, "Adobe component", "Shared Adobe software. We couldn’t verify a separate update.");
        }

        if (app.PackageFamilyName is null) return DesktopComponent(app);
        if (app.InstallerType == "msix" && app.IdentityEvidence is [{ Kind: "winget-msix" } registration])
            return SharedFramework(app, registration);

        if (app is not { InstallerType: "msix", Scope: "user", PackageFamilyName: { } family } ||
            app.IdentityEvidence.Count(w => w.Kind == "msix") != 1) return null;
        var package = app.IdentityEvidence.First(w => w.Kind == "msix");
        if (!package.Key.Equals(family, StringComparison.OrdinalIgnoreCase) || package.Scope != app.Scope ||
            package.PublisherIdentity is not { } publisher || package.FullName is not { } full ||
            !full.StartsWith($"{package.Name}_{app.InstalledVersion}_", StringComparison.OrdinalIgnoreCase) ||
            !full.EndsWith("_" + family.Split('_')[^1], StringComparison.OrdinalIgnoreCase) ||
            app.IdentityEvidence.Any(w => w.Kind != "msix" && (w.Kind != "winget-msix" || w.FullName != full))) return null;

        if (publisher == "CN=Microsoft Windows, O=Microsoft Corporation, L=Redmond, S=Washington, C=US"
            && package.Key == package.Name + "_cw5n1h2txyewy")
        {
            var picker = package.Name.Equals("1527c705-839a-4832-9118-54d4Bd6a0c89", StringComparison.OrdinalIgnoreCase);
            return new(picker ? "Windows File Picker" : app.Name, "Windows component",
                picker ? "Windows uses this dialog to open and save files. Check Windows Update for system updates."
                       : "Part of Windows. Check Windows Update for system updates.") { UsesWindowsUpdate = true };
        }
        if (publisher == "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US"
            && package.Key == package.Name + "_8wekyb3d8bbwe")
        {
            if (package.WindowsSystemApp)
                return new(app.Name, "Windows component", "Part of Windows. Check Windows Update for system updates.")
                    { UsesWindowsUpdate = true };
            return package.Name switch
            {
                "Microsoft.PowerToys.FileLocksmithContextMenu" or "Microsoft.PowerToys.ImageResizerContextMenu"
                    or "Microsoft.PowerToys.PowerRenameContextMenu" or "Microsoft.PowerToys.SparseApp"
                    => new(package.Name == "Microsoft.PowerToys.SparseApp" ? "PowerToys integration" : app.Name,
                        "PowerToys component", "Check the main PowerToys app for updates to this Windows integration."),
                "Microsoft.Office.ActionsServer" or "Microsoft.OfficePushNotificationUtility"
                    => new(package.Name == "Microsoft.Office.ActionsServer" ? "Office actions" : "Office notifications",
                        "Office component", "Check for updates from an Office app."),
                "Microsoft.Teams.SlimCoreVdiHost.win-x64" => new(app.Name, "Teams component", "Check Microsoft Teams for updates."),
                "Microsoft.Winget.Source" => new("Windows Package Manager catalog", "WinGet catalog",
                    "This package contains the app catalog WinGet uses to find updates."),
                "Microsoft.MicrosoftEdge.Stable" when package.Architecture == "neutral" =>
                    new("Microsoft Edge integration", "Edge component",
                        "Windows registers this package separately. Check the Microsoft Edge browser for updates."),
                _ => null
            };
        }
        return package.Key switch
        {
            "AdobeAcrobatDCCoreApp_33qsgwvbcw8mw" when package.Name == "AdobeAcrobatDCCoreApp" &&
                publisher.StartsWith("CN=Adobe Inc., OU=Acrobat DC, O=Adobe Inc.,", StringComparison.Ordinal)
                => new("Adobe Acrobat integration", "Acrobat component", "Adds Acrobat actions to Windows. Check the main Acrobat app for updates."),
            "AdobeNotificationClient_enpm4xejd91yc" when package.Name == "AdobeNotificationClient" &&
                publisher.StartsWith("CN=Adobe Inc., OU=AAM 256, O=Adobe Inc.,", StringComparison.Ordinal)
                => new("Adobe notifications", "Adobe component", "Handles Adobe notifications. Check Creative Cloud for updates."),
            _ => null
        };
    }
}
