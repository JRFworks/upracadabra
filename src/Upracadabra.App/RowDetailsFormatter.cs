using Upracadabra.Core.AppUpdates;
using System.Text;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
using Upracadabra.Platform.Windows.AppUpdates;

namespace Upracadabra.App;
public static class RowDetailsFormatter
{
    // The user can copy exactly these fields. Paths, registry keys, command
    // lines and raw provider diagnostics are not part of the clipboard text.
    internal static string Facts(AppRow row, DateTimeOffset now) =>
        string.Join("\n", Fields(row, now).Select(field => field.Label + "    " + field.Value));

    internal static string SetupName(AppRow row) => row.Catalog.DisplayLatest?.Binding.PackageId switch
    {
        WindowsPublisherReleases.BuildTools => "Visual Studio Installer",
        WindowsPublisherReleases.NvidiaApp => "NVIDIA Setup",
        _ => "Publisher"
    };

    internal static IReadOnlyList<(string Label, string Value)> Fields(AppRow row, DateTimeOffset now)
    {
        var app = row.Installed;
        var facts = new List<(string, string)>();
        void Add(string key, string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Equals("unknown", StringComparison.OrdinalIgnoreCase)) return;
            var clean = string.Concat(value.Where(c => !char.IsControl(c))).Trim();
            if (clean.Length > 0) facts.Add((key, clean));
        }
        Add("App", app.Name);
        Add("Publisher", app.Publisher);
        if (row.FrameworkRelease is not null || RowPresentation.ListedDisplayVersion(row) is not null) Add("Package build", app.InstalledVersion);
        Add(row.IsStale ? "Last seen" : "Installed", RowPresentation.InstalledVersion(row));
        if (RowPresentation.HasVisibleAvailableVersion(row, now) && !row.IsStale)
            Add(RowPresentation.IsIndependentReference(row, now) && !RowPresentation.CanReviewHere(row, now)
                ? "Reference" : "Available", RowPresentation.AvailableVersion(row, now));
        Add("Installation", app.Scope switch { "user" => "This user", "machine" => "All users", _ => null });
        Add("Architecture", app.Architecture);
        Add("Format", app.InstallerType?.ToUpperInvariant());
        if (row.IsStale)
        {
            Add("Status", "Check needed");
            return facts;
        }
        Add("Checked", row.Catalog.CheckedAt == default ? null : row.Catalog.CheckedAt.ToLocalTime().ToString("g"));
        if (row.OwnRelease is { } own)
        {
            Add("Source", "GitHub Releases");
            Add("Latest stable", own.Version);
            return facts;
        }
        if (row.Catalog is { Confidence: MatchConfidence.High, IdentityConflict: false, Latest: { } release }
            && release.SourceId == ManifestResolver.PublicSourceId)
        {
            Add("WinGet package", release.PackageId);
            Add("Catalog version", release.Version);
        }
        foreach (var observation in row.Catalog.Observations.Where(o =>
                     o.Binding.ProviderId != "winget" && o.Binding.Binds(app) && o.IsFresh(now)))
        {
            var provider = observation.Binding.ProviderId switch
            {
                AdobeReleases.Id => "Adobe", GitHubReleaseProvider.Id => "GitHub",
                MozillaReleaseProvider.Id => "Mozilla", _ => "Publisher"
            };
            Add(provider + " release", observation.Version);
        }
        if (row.Catalog.Store is { IsCached: false } store)
        {
            var opinion = Core.Store.StorePreferencePolicy.GetOpinion(row, now);
            Add("Microsoft Store", opinion switch
            {
                Core.Store.StoreCheckOutcome.UpdateAvailable => "Update available",
                Core.Store.StoreCheckOutcome.Current => "Up to date",
                _ when store.TimedOut => "Timed out",
                _ when store.Outcome == Core.Store.StoreCheckOutcome.Failed => "Check unavailable",
                _ => "No confirmed result"
            });
        }
        if (row.Catalog.RuntimeDownload is { } download) Add("Microsoft download", download.Version);
        return facts.Distinct().ToArray();
    }
    public static string RelatedHeading(AppRow row) => row.Related.Any(x => x.OtherVersion)
        ? "Earlier version reported by WinGet" : row.Related.Count == 1 ? "1 component" : $"{row.Related.Count} components";
    public static string RelatedText(AppRow row) => string.Join("\n", row.Related.Select(x => x.OtherVersion
        ? $"{x.Row.Installed.InstalledVersion}  ·  Windows didn’t report this version for your account."
        : $"{ComponentName(x.Row)}  ·  {RowPresentation.InstalledVersion(x.Row)}"));

    private static string ComponentName(AppRow row) =>
        row.Installed.IdentityEvidence.FirstOrDefault(w => w.Kind == "msix")?.Name switch
        {
            "Microsoft.PowerToys.FileLocksmithContextMenu" => "File Locksmith menu",
            "Microsoft.PowerToys.ImageResizerContextMenu" => "Image Resizer menu",
            "Microsoft.PowerToys.PowerRenameContextMenu" => "PowerRename menu",
            "Microsoft.MicrosoftOfficeHub" => "Copilot integration",
            "Microsoft.OneDriveSync" => "OneDrive sharing",
            "Microsoft.OneDrive.Photos" => "OneDrive Photos",
            "NotepadPlusPlus" or "BDContextualMenu" or "Microsoft.VisualStudioCodeInsiders" => "File Explorer menu",
            _ => RowPresentation.Title(row, DateTimeOffset.UtcNow)
        };
    public static string Summary(AppRow row, DateTimeOffset now)
    {
        var title = RowPresentation.Title(row, now);
        var version = RowPresentation.InstalledVersion(row);
        var target = RowPresentation.HasVisibleAvailableVersion(row, now)
            ? RowPresentation.IsIndependentReference(row, now) && !RowPresentation.CanReviewHere(row, now)
                ? $"   ·   Reference {RowPresentation.AvailableVersion(row, now)}"
                : $"  →  {RowPresentation.AvailableVersion(row, now)}"
            : "";
        return $"{title}   ·   {version}{target}\n{NextStep(row, now)}";
    }
    internal static string NextStep(AppRow row, DateTimeOffset now)
    {
        if (row.IsStale) return "Select Check now to verify installed versions and available updates.";
        if (row.FollowUp == PreviousUpdate.Restart) return "Restart Windows before trying this update again.";
        if (row.OwnRelease is { } own)
        {
            if (!own.IsFresh(now)) return "Select Check now to check for a newer release.";
            return row.Status switch
            {
                AppStatus.UpdateAvailable => "Setup will close Upracadabra to finish the update.",
                AppStatus.InstalledNewer => $"You’re running a newer version than the latest release on GitHub ({own.Version}).",
                AppStatus.NoNewerCatalogVersion => $"Your version matches the latest release on GitHub ({own.Version}).",
                AppStatus.Unmatched => "No stable release has been published on GitHub yet.",
                _ => "Couldn’t verify the latest release on GitHub. Select Check now to retry."
            };
        }
        if (row.SharedRuntimeReason is { } reason) return reason;
        if (row.FrameworkRelease is not null) return RowPresentation.AutomaticUpdateReason(row, now);
        if (row.SharedOfficeUpdate) return "The Office update covers this app too.";
        var store = Core.Store.StorePreferencePolicy.GetOpinion(row, now);
        if (store == Core.Store.StoreCheckOutcome.UpdateAvailable)
            return (RowPresentation.HasVisibleAvailableVersion(row, now) ? "Microsoft Store manages this update."
                : "The Store found an update but didn’t list its version.") + " Open Microsoft Store to install it.";
        if (store == Core.Store.StoreCheckOutcome.Current) return "Microsoft Store reports this app is up to date.";
        if (RowPresentation.CanReviewHere(row, now))
        {
            if (row.FollowUp == PreviousUpdate.ReviewIndividually)
                return "The previous update needs review. Check the version before trying again.";
            if (row.Catalog.PythonSetup is not null)
                return "Python Setup can update this copy for all users. Close apps using Python 3.15 first.";
            if (row.Catalog.VendorTarget is not null) return "Review the Mozilla update before installation.";
            if (RowPresentation.IsIndependentReference(row, now))
                return "WinGet can update this copy. The separate publisher release is for an unconfirmed edition.";
            if (row.Catalog.Latest?.IsApplicable == false)
                return "WinGet will check that the installer works with this copy before updating.";
            return AppUpdateEligibility.CanBatch(row, now)
                ? "Upracadabra can update this app with WinGet."
                : "WinGet will check the installer for this copy before updating.";
        }
        if (RowPresentation.CanReviewPublisher(row, now))
            return row.Catalog.DisplayLatest!.Binding.PackageId == WindowsPublisherReleases.BuildTools
                ? "Finish any builds first. Visual Studio Installer updates this copy to the latest Stable release, which may be newer than shown."
                : "Upracadabra verifies the signed download. Finish in NVIDIA Setup. This update is for NVIDIA App only.";
        if (RowPresentation.LocalClient(row, now) is { } client)
            return client switch
            {
                UpdateClient.Firefox => "In Firefox, choose Help → About Firefox to check this copy for updates.",
                UpdateClient.Resolve => "Back up your projects. Choose DaVinci Resolve → Check for Updates.",
                UpdateClient.Edge => "In Edge, choose Help and feedback → About Microsoft Edge.",
                UpdateClient.Chrome => "In Chrome, choose Help → About Google Chrome.",
                UpdateClient.GHub => "In G HUB, open Settings and check for updates.",
                _ => "Check for updates in the app."
            };
        if (RowPresentation.UsesCreativeCloud(row, now))
            return "Adobe manages updates in Creative Cloud. Choose Apps → Manage updates.";
        if (row.Status == AppStatus.NoNewerDownload)
            return "Microsoft’s download is the same version as this runtime or older.";
        if (row.Catalog.RuntimeDownload is not null && row.Status == AppStatus.UnknownVersion)
            return "Microsoft’s download version couldn’t be verified. Select Check now to try again.";
        if (RowPresentation.IsIndependentReference(row, now) &&
            row.Catalog.DisplayLatest?.Binding is { ProviderId: MozillaReleaseProvider.Id, ComparisonSupported: false })
            return "We couldn’t confirm this copy’s release channel. In Firefox, open Help → About Firefox to check for updates.";
        if (RowPresentation.IsIndependentReference(row, now))
            return row.Catalog.DisplayLatest!.Binding.ComparisonSupported
                ? "We couldn’t compare this release with your installed version. It’s shown for reference only."
                : "We couldn’t confirm your installed edition. This release is shown for reference only.";
        if (RowPresentation.HasPageAction(row, now))
        {
            if (row.Catalog.InstalledCopy?.UpdateAssessment?.Access == InstallerAccess.SignIn)
                return "This installer requires a sign-in. Follow the publisher’s instructions to update.";
            if (UpdateDistribution.IsStore && row.Catalog.InstalledCopy?.UpdateAssessment?.Access == InstallerAccess.CallerElevation)
                return "This installer requires an administrator to start it. Upracadabra runs as a standard user.";
            if (RowPresentation.RuntimeArchitecture(row) is { } arch)
                return $"WinGet couldn’t confirm an installer for this runtime. Choose the {arch} download from Microsoft.";
            if (RowPresentation.GetPageUri(row, now) == FirefoxReleaseEvidence.Guide)
                return "Firefox has its own updater. Open Help → About Firefox to check this copy.";
            if (NativeElevationPolicy.NeedsWindowsServicing(row.Catalog.Latest))
                return "Windows manages this component. Microsoft’s guide explains how to update it.";
            var binding = RowPresentation.GetPageAction(row, now)?.Binding;
            return binding?.PackageId switch
            {
                WindowsPublisherReleases.WindowsSdk =>
                    $"If you use Visual Studio, update it first and check again. For a standalone SDK, choose {RowPresentation.AvailableVersion(row, now)} on Microsoft’s downloads page.",
                WindowsPublisherReleases.BuildTools =>
                    "Open Visual Studio Installer and select Update next to Build Tools 2026.",
                WindowsPublisherReleases.Resolve =>
                    $"Back up your projects. Choose the Windows download for your edition of Resolve {RowPresentation.AvailableVersion(row, now)}.",
                WindowsPublisherReleases.NvidiaApp =>
                    "Choose Windows on NVIDIA’s app page. This checks the app itself. Drivers are managed separately.",
                WindowsPublisherReleases.GHub =>
                    "Open G HUB and check for updates in Settings.",
                WindowsPublisherReleases.Office =>
                    "Office manages these updates together. In an Office app, choose File → Account → Update Options → Update Now.",
                WindowsPublisherReleases.Python =>
                    $"WinGet couldn’t verify an update for Python {RowPresentation.InstalledVersion(row)}. On python.org, choose {PythonInstaller(binding.ReleaseChannel)} for {RowPresentation.AvailableVersion(row, now)}.",
                "Microsoft.Edge" => "Edge manages its own updates. Choose Settings → About Microsoft Edge.",
                "Microsoft.PowerToys" => "In PowerToys, open General to check for updates. WinGet couldn’t confirm an installer for this copy.",
                "Microsoft.PowerShell" => "PowerShell updates depend on how it was installed. Microsoft’s guide lists the options.",
                "Oracle.VirtualBox" => "WinGet couldn’t confirm the installer. Shut down all virtual machines before updating manually.",
                _ when row.Installed.InstallerType == "msix" =>
                    "A newer package exists, but delivery to this installation hasn’t been confirmed.",
                _ => "WinGet couldn’t confirm an installer for this copy. The publisher lists a newer release."
            };
        }
        if (RowPresentation.IsDesktopPreview(row))
            return "This preview hasn’t been matched to a published release.";
        if (row.Status == AppStatus.Unmatched && Core.Inventory.InstalledComponent.Identify(row.Installed) is { } part)
            return part.Detail;
        if (row.Status == AppStatus.Unmatched && row.Catalog.Store is { IsCached: false, DesktopIssue: Core.Store.DesktopCatalogIssue.TermsRequired })
            return "Select Check now to review Microsoft’s current terms.";
        if (row.Status == AppStatus.Unmatched && row.Catalog.Store is { IsCached: false, DesktopIssue: not null })
            return "The Store couldn’t check this app. No other source confirmed its version.";
        if (row.Status is AppStatus.Unmatched or AppStatus.CheckFailed or AppStatus.NotChecked &&
            row.Catalog.Store is { IsCached: false, TimedOut: true })
            return "The Store took too long to respond. Select Check now to try again.";
        if (RowPresentation.CanSayUpToDate(row, now)) return "This version matches the latest release we could verify.";
        return row.Status switch
        {
            AppStatus.Unmatched when row.Installed.InstallerType == "msix" =>
                "The Store hasn’t confirmed a version for this package. Some packages are managed by Windows.",
            AppStatus.Unmatched => "No trusted catalog matched this installation. Use the app’s own updater if it has one.",
            AppStatus.Ambiguous => "Several releases could match this installation. We can’t safely choose one.",
            AppStatus.UnknownVersion => "We couldn’t compare the installed and published versions reliably.",
            AppStatus.CheckFailed => "The update source didn’t respond. Select Check now to try again.",
            AppStatus.NotChecked => "Select Check now to check installed apps and their update sources.",
            AppStatus.InstalledNewer => "Your installed version is newer than the catalog release.",
            AppStatus.NoNewerCatalogVersion => "No newer version was found in the sources we checked.",
            _ => "A newer release exists. We couldn’t verify an installer or update page for this copy."
        };
    }

    private static string PythonInstaller(string? channel) => channel?.Split('-').Last() switch
    {
        "64" => "Windows installer (64-bit)",
        "32" => "Windows installer (32-bit)",
        "arm64" => "Windows installer (ARM64)",
        _ => "the matching Windows installer"
    };

    private static string RawObservation(string? value) => value is null ? "Unknown (missing)" : value.Length == 0 ? "Unknown (empty)"
        : string.IsNullOrWhiteSpace(value) ? "Unknown (whitespace: " + System.Text.Json.JsonSerializer.Serialize(value) + ")"
        : value.Any(char.IsControl) || value != value.Trim() ? System.Text.Json.JsonSerializer.Serialize(value) : value;
    public static string Format(AppRow row)
    {
        if (row.OwnRelease is not null) return Facts(row, DateTimeOffset.UtcNow);
        static string Known(string? value, string unknown) => string.IsNullOrWhiteSpace(value) ? unknown : value;
        static string Channel(string? value) => value is null ? "unknown" : value.Length == 0 ? "default" : value;
        var latest = row.Catalog.Latest;
        var page = OfficialPagePolicy.Sanitize(row);
        var providerPage = ProviderPagePolicy.GetAction(row, DateTimeOffset.UtcNow);
        var productPage = providerPage?.Page ?? ProductPagePolicy.Sanitize(row, DateTimeOffset.UtcNow);
        var observations = row.Installed.ConflictingVersions ? $"\nConflicting installed observations: {string.Join(", ", row.Installed.ObservedVersions.Select(RawObservation))}" : "";
        var identityObservations = "";
        if (row.Catalog.IdentityConflict || row.Catalog.Observations.Count == 0)
        {
            identityObservations = row.Catalog.IdentityConflict
                ? "\nIdentity conflict: installed identity observations disagree or are incomplete; product identity remains unresolved."
                : "\nProvider observations: unavailable; retained installed identity observations are unresolved.";
            identityObservations += "\nCurrent installed identity observations (unresolved):"
                + $"\nName: {RawObservation(row.Installed.Name)} | Publisher: {RawObservation(row.Installed.Publisher)}"
                + $"\nInstalled channel observation: {Channel(row.Installed.Channel)} | Retained channel observations: {(row.Installed.ObservedChannels.Count == 0 ? "none" : string.Join(", ", row.Installed.ObservedChannels.Select(x => x.Length == 0 ? "default" : RawObservation(x))))}"
                + (row.Installed.IdentityEvidenceIncomplete ? "\nIdentity observations are incomplete; retained witnesses do not establish product identity." : "")
                + (row.Installed.IdentityEvidence.Count == 0 ? "\nNo retained identity witnesses." : "\n" + string.Join("\n", row.Installed.IdentityEvidence.Select(x =>
                    $"{x.Kind}: {RawObservation(x.Key)} | {RawObservation(x.Name)} | {RawObservation(x.Publisher)} | {x.Scope} | view {x.View ?? "unknown"} | raw version {RawObservation(x.Version)}"
                    + (x.Kind == "msi" ? $" | MSI family {x.UpgradeCode ?? "unknown"} | product state {x.ProductState?.ToString() ?? "unknown"}" : "")
                    + (x.Kind == "msix" ? $" | Publisher identity {RawObservation(x.PublisherIdentity)}" : ""))));
        }
        if (row.Catalog.PythonSetup is { } python && RowPresentation.CanReviewHere(row, DateTimeOffset.UtcNow))
            return $"Python Setup · 64-bit · All users\nPython {RowPresentation.InstalledVersion(row)} → {python.Version}\n"
                + $"WinGet couldn’t match the installed version. Python’s signed installer supports this installation.\n"
                + $"Source: python.org\nWinGet package: {PythonSetupPolicy.Package}\nSHA-256: {python.Sha256}";
        var text = new StringBuilder($"{RowPresentation.AutomaticUpdateReason(row,DateTimeOffset.UtcNow)}\n\n{row.Installed.Name}\nInstalled: {RowPresentation.InstalledVersion(row)} | {row.Installed.Architecture ?? "architecture unknown"} | {row.Installed.Scope ?? "scope unknown"} | {row.Installed.InstallerType ?? "installer type unknown"}{observations}{identityObservations}\nProductCode: {row.Installed.ProductCode ?? "unknown"} | Package family: {row.Installed.PackageFamilyName ?? "unknown"}\nInstance: {row.Installed.Identity}\nLatest observed: {row.Catalog.DisplayLatest?.Version ?? latest?.Version ?? "unknown"}\nNative update target: {(row.Catalog.VendorTarget is null && RowPresentation.CanReviewHere(row,DateTimeOffset.UtcNow) ? SelectedExecutionTarget.For(row)?.Version ?? "unavailable" : "unavailable")} | Relation: {row.Catalog.Relation} | Check: {row.Catalog.Outcome}\nLatest in catalog: {latest?.Version ?? "unknown"}\nCatalog ID: {latest?.PackageId ?? "unresolved"} | Source: {latest?.SourceId ?? "unresolved"} | Channel: {Channel(latest?.Channel)} | Confidence: {row.Catalog.Confidence}\nCatalog installer compatibility: {Known(latest?.Architecture, "architecture unknown")} | {Known(latest?.Scope, "scope unknown")} | {Known(latest?.InstallerType, "type unknown")}\n{row.Catalog.Evidence}\nWinGet acquisition-page check: {page.Reason}\nOfficial acquisition page: {providerPage?.Page.AbsoluteUri ?? page.Uri?.AbsoluteUri ?? "not verified"}\nOfficial product page: {productPage?.AbsoluteUri ?? "not verified"}\nWinGet catalog metadata can lag the vendor. A newer observed version does not change the native update target.\nSources: {string.Join(", ", row.Installed.Origins)}\nCatalog metadata: {latest?.SourceUpdatedAt?.ToLocalTime().ToString("g") ?? "unknown age"} | Checked: {row.Catalog.CheckedAt.ToLocalTime():g}");
        if (row.Catalog.Store is {} store)
            text.Append($"\n\nMicrosoft Store check: {store.Outcome} | Effective opinion: {Upracadabra.Core.Store.StorePreferencePolicy.GetOpinion(row, DateTimeOffset.UtcNow)}\nQuery identity: {store.IdentityKind} | {store.QueryIdentity}\nInstalled registration: {store.RegistrationIdentity} | raw version {store.InstalledVersion} | {store.Scope} | {store.Architecture}\nObserved: {store.CheckedAt:O} | CLI {store.CliVersion} | cached {store.IsCached}\n{store.Reason}");
        if (row.Catalog.Servicing is {} servicing)
        {
            text.Append($"\nRuntime servicing rule: {servicing.RuleId} | Observed: {servicing.ObservedAt:O}\nBundle owner: {servicing.OwnerProductCode} | Provider: {servicing.OwnerProvider} | Raw bundle: {servicing.OwnerVersion}\nOwned component comparison floor: {VCRuntimeServicingPolicy.ComparisonVersion(row.Installed, latest, servicing, DateTimeOffset.UtcNow) ?? "unverified"} | Architecture: {servicing.Architecture}");
            foreach (var component in servicing.Components.Where(x => x is not null))
                text.Append($"\nComponent provider: {component.Provider} | ProductCode: {component.ProductCode} | MSI version: {component.InstalledVersion} | Provider version: {component.ProviderVersion} | Scope: {component.Scope} | Product state: {component.ProductState} | Owner registered: {component.OwnerRegistered}\n{component.Name} | {component.Publisher}");
        }
        if (row.Catalog.VendorTarget is {} vendor) text.Append($"\nSelected execution: Mozilla {vendor.Version}; independently proven Release / x64 / en-US at {row.Installed.FirefoxInstallation!.Root}. The original native channel and catalog reference remain above.");
        if (row.OfficeProducts.Count > 1)
            text.Append("\nOne Office update covers " + string.Join(", ", row.OfficeProducts) + ".");
        if (RowPresentation.BlockReasonHere(row) is {} reason) text.Append("\n" + reason);
        if (RowPresentation.IsIndependentReference(row)) text.Append("\n" + RowPresentation.ComparisonLimit(row));
        if (latest?.IsApplicable == false) text.Append("\n" + RowPresentation.GenericPreviewAdvisory);
        foreach (var observation in row.Catalog.Observations)
        {
            var binding = observation.Binding;
            if (binding.IndependentIdentity) text.Append("\n" + (row.Catalog.IdentityConflict ? "Retained independent binding observations (unresolved): " : "Independent installed-product proof: ") + string.Join("; ", binding.IdentityEvidence.Select(x => $"{x.Kind}: {x.Key} | {x.Name} | {x.Publisher} | {x.Scope} | view {x.View ?? "unknown"} | raw version {RawObservation(x.Version)}")));
            text.Append($"\n\nProvider: {binding.ProviderId} | Source: {binding.SourceId} | Package: {binding.PackageId} | Installed channel: {Channel(binding.Channel)} | Release channel: {Channel(binding.ReleaseChannel ?? binding.Channel)}\nObserved: {observation.Version ?? "unknown"} | Relation: {observation.Relation} | State: {observation.State} | {(!binding.Binds(row.Installed) ? "binding changed. Select Check now" : observation.IsFresh(DateTimeOffset.UtcNow) ? "current check" : "Select Check now")}\nChecked: {observation.CheckedAt.ToLocalTime():g} | Published: {observation.PublishedAt?.ToLocalTime().ToString("g") ?? "not supplied"}\nMetadata: {observation.MetadataUri?.AbsoluteUri ?? "not supplied"}\nOfficial page evidence: {observation.OfficialPage?.AbsoluteUri ?? "not verified"}\nInstance: {binding.InstalledIdentity} | Scope: {binding.Scope ?? "unknown"} | Architecture: {binding.Architecture ?? "unknown"}\n{observation.Evidence}");
        }
        foreach (var related in row.Related)
            text.Append($"\n\n{(related.OtherVersion ? "Other WinGet record" : "Windows component")}\n")
                .Append(Format(related.Row with { Related = [] }));
        return text.ToString();
    }
}
