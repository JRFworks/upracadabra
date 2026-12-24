using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Store;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;
namespace Upracadabra.App;
public static class RowPresentation
{
    internal static bool CanReviewOwnUpdate(AppRow row, DateTimeOffset now) =>
        !UpdateDistribution.IsStore && row is { IsStale: false, Status: AppStatus.UpdateAvailable,
            FollowUp: PreviousUpdate.None, OwnRelease: { OfferToken: { } id, Version: { } version } release }
        && id != Guid.Empty && release.IsFresh(now) && !row.Catalog.IdentityConflict
        && Version.TryParse(version, out var next) && Version.TryParse(row.Installed.InstalledVersion, out var current)
        && next > current;

    // The Store package has no administrator worker or custom Mozilla installer.
    internal static bool CanReviewHere(AppRow row, DateTimeOffset now) =>
        row.OwnRelease is null && row.FollowUp != PreviousUpdate.Restart &&
        (!UpdateDistribution.IsStore || (row.Catalog.VendorTarget is null
            && !NativeElevationPolicy.NeedsWindowsServicing(row.Catalog.Latest)))
        && AppUpdateEligibility.CanReview(row, now);
    private static readonly Uri WslGuide = new("https://learn.microsoft.com/en-us/windows/wsl/basic-commands#update-wsl");
    private static bool UseWslGuide(AppRow row, DateTimeOffset now) =>
        UpdateDistribution.IsStore && NativeElevationPolicy.NeedsWindowsServicing(row.Catalog.Latest)
        && string.Equals(row.Installed.PackageFamilyName,
            "MicrosoftCorporationII.WindowsSubsystemForLinux_8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase)
        && row.Catalog.Confidence == MatchConfidence.High && row.Catalog.Outcome == CheckOutcome.Success
        && AppUpdateEligibility.HasReviewEvidence(row, now);
    internal static string? BlockReasonHere(AppRow row) => UpdateDistribution.IsStore && row.Catalog.VendorTarget is not null
        ? "Open Firefox and choose Help > About Firefox to update."
        : UseWslGuide(row, DateTimeOffset.UtcNow) ? "Use Microsoft’s instructions to update WSL. Windows may require administrator permission."
        : AppUpdateEligibility.ReviewBlockReason(row);
    internal static bool CanReviewPublisher(AppRow row, DateTimeOffset now) =>
        row.Catalog.DisplayLatest?.LocalSetupVerified == true && WindowsPublisherReleases.IndividualSetup(row, now) is not null;
    internal const string GenericPreviewAdvisory = "Generic catalog preview is not installed-aware proof. Native applicability needs review.";
    public static string NativeActionLabel(AppRow row) =>
        row.FollowUp == PreviousUpdate.ReviewIndividually ? "Review again" : "Update";
    // The primary version is the action's exact target; keep other observations explicitly secondary.
    public static string AvailableVersion(AppRow row) => AvailableVersion(row, DateTimeOffset.UtcNow);
    public static string AvailableVersion(AppRow row, DateTimeOffset now) => row.OwnRelease is { } own
        ? CanReviewOwnUpdate(row, now) ? own.Version! : "Unknown" : StorePreferencePolicy.GetOpinion(row, now) == StoreCheckOutcome.UpdateAvailable
        ? row.Catalog.Store!.OfferedVersion ?? "Unknown" : RowPresentation.CanReviewHere(row, now)
        ? SelectedExecutionTarget.For(row)!.Version : row.Catalog.RuntimeDownload is { } download
        ? VCRuntimeServicingPolicy.CompareDownload(row.Installed, row.Catalog, now) == VersionRelation.Greater ? download.Version! : "Unknown"
        : CurrentDisplay(row, now)?.Version
            ?? (row.Catalog.Observations.Count > 0
                ? row.Catalog.Observations.FirstOrDefault(x => x.Binding.Binds(row.Installed) && x.IsFresh(now) && x.Binding == row.Catalog.NativeBinding)?.Version
                : (row.Catalog.NativeBinding is null || row.Catalog.NativeBinding.Binds(row.Installed)) && !AppStatusEvaluator.IsStale(row.Catalog, now) ? row.Catalog.Latest?.Version : null) ?? "Unknown";
    private static ReleaseObservation? CurrentDisplay(AppRow row, DateTimeOffset now) => row.Catalog.DisplayLatest is { } display
        && display.Binding.Binds(row.Installed) && display.IsFresh(now) ? display : null;
    public static string SecondaryVersion(AppRow row) => SecondaryVersion(row, DateTimeOffset.UtcNow);
    public static string SecondaryVersion(AppRow row, DateTimeOffset now)
    {
        if (row.IsStale || !RowPresentation.CanReviewHere(row, now)) return "";
        var display = row.Catalog.DisplayLatest;
        if (display is not null && display.Binding.Binds(row.Installed) && display.IsFresh(now)
            && display.Version != SelectedExecutionTarget.For(row)!.Version)
            return $"{(display.Relation == VersionRelation.Unknown ? "Reference" : "Latest observed")}: {display.Version}";
        return row.Catalog.VendorTarget is null && row.Catalog.Latest is {} greatest && greatest.Version != SelectedExecutionTarget.For(row)!.Version
            ? $"Catalog latest: {greatest.Version}" : "";
    }
    public static string? RuntimeArchitecture(AppRow row) => row.Catalog.Latest is { } release
        && VCRuntimeServicingPolicy.MayApply(row.Installed, release.SourceId, release.PackageId)
        ? VCRuntimeServicingPolicy.ArchitectureFor(release.SourceId, release.PackageId) : null;
    public static string Title(AppRow row, DateTimeOffset now) =>
        row.InstallationLabel is { } label ? $"{BaseTitle(row,now)} ({label})" : BaseTitle(row,now);
    private static string BaseTitle(AppRow row, DateTimeOffset now) =>
        row.OwnRelease is not null ? row.Installed.Name.EndsWith(" preview", StringComparison.Ordinal) ? "Upracadabra! (preview)" : "Upracadabra!" :
        !row.SharedRuntimeListedSeparately && row.Status == AppStatus.UpdateAvailable
        && RuntimeArchitecture(row) is { } arch && (CurrentServicing(row, now)
            || row.Catalog.InstalledCopy is { State: InstalledCopyState.Exact } copy && copy.Binds(row.Installed, row.Catalog.Latest!))
        ? $"Microsoft Visual C++ v14 ({arch})" :
        row.Catalog.NativeBinding is { PackageId: "Oracle.VirtualBox" } native && native.Binds(row.Installed)
            && row.Installed.Name == $"Oracle VirtualBox {row.Installed.InstalledVersion}" ? "Oracle VirtualBox" :
        CurrentDisplay(row, now) is { Binding: { ProviderId: WindowsPublisherReleases.Id,
            PackageId: WindowsPublisherReleases.NvidiaApp } } ? "NVIDIA App" :
        CurrentDisplay(row, now) is { Binding: { ProviderId: WindowsPublisherReleases.Id,
            PackageId: WindowsPublisherReleases.WindowsSdk } } ? "Windows SDK" :
        CurrentDisplay(row, now) is { Binding.ProviderId: DesktopReleases.Id } desktop
            ? desktop.Binding.PackageId switch
            {
                "Oracle.VirtualBox" => "Oracle VirtualBox",
                "dupeGuru.dupeGuru" => "dupeGuru",
                "Upscayl.Upscayl" => "Upscayl",
                _ => row.Installed.Name
            } : InstalledComponent.Identify(row.Installed)?.Title ?? row.Installed.Name;
    // Presentation only. A registry view identifies a location, never CPU architecture.
    internal static void LabelCopies(AppRow[] rows)
    {
        foreach (var group in Enumerable.Range(0, rows.Length)
            .GroupBy(i => rows[i].Installed.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (group.Count() < 2) continue;
            var copies = group.Select(i => (Index:i, App:rows[i].Installed)).ToArray();
            var labels = new List<string>[copies.Length];
            for (var i = 0; i < labels.Length; i++) labels[i] = [];
            AddDifference(PackageArchitecture);
            AddDifference(app => app.Scope switch { "user" => "This user", "machine" => "All users", _ => null });
            if (labels.All(label => label.Count == 0)) AddDifference(RegistryViewLabel);
            for (var i = 0; i < copies.Length; i++)
            {
                if (labels[i].Count == 0) continue;
                int index = copies[i].Index;
                rows[index] = rows[index] with { InstallationLabel = string.Join(" · ",labels[i]) };
            }

            void AddDifference(Func<InstalledApp,string?> label)
            {
                var values = copies.Select(copy => label(copy.App)).ToArray();
                if (values.OfType<string>().Distinct().Count() < 2) return;
                for (var i = 0; i < values.Length; i++)
                    if (values[i] is { } value) labels[i].Add(value);
            }
        }
    }

    private static string? RegistryViewLabel(InstalledApp app)
    {
        if (app.IdentityEvidenceIncomplete) return null;
        var views = app.IdentityEvidence.Where(w => w.Kind == "registry").ToArray();
        if (views is [{ View:"32" }]) return "32-bit registry";
        if (views is [{ View:"64" }]) return "64-bit registry";
        if (app.IdentityEvidence is not [{ Kind:"winget-arp" } proof] || proof.Key != app.CatalogPackageId ||
            proof.Key.Split('\\') is not ["ARP", "Machine" or "User", var view, _]) return null;
        return view switch { "X86" => "32-bit registry", "X64" => "64-bit registry", _ => null };
    }

    private static string? PackageArchitecture(InstalledApp app)
    {
        if (app.Architecture is "x86" or "x64" or "arm64" or "arm" or "neutral") return app.Architecture;
        if (app.IdentityEvidenceIncomplete || app.PackageFamilyName is not { } family ||
            app.IdentityEvidence is not [{ Kind:"winget-msix", FullName:{ } full } proof] ||
            !proof.Key.Equals(@"MSIX\" + full, StringComparison.OrdinalIgnoreCase) || proof.Key != app.CatalogPackageId ||
            full.Split('_') is not [var name, var version, var arch, _, var publisher] ||
            !family.Equals(name + "_" + publisher, StringComparison.OrdinalIgnoreCase) || version != app.InstalledVersion)
            return null;
        return arch is "x86" or "x64" or "arm64" or "arm" or "neutral" ? arch : null;
    }

    public static string InstalledVersion(AppRow row) =>
        !row.SharedRuntimeListedSeparately && row.Status is AppStatus.UpdateAvailable or AppStatus.NoNewerDownload && !row.IsStale
        && VCRuntimeServicingPolicy.ComparisonVersion(row.Installed, row.Catalog.Latest, row.Catalog.Servicing, DateTimeOffset.UtcNow) is { } floor
        ? floor : row.FrameworkRelease ?? PythonDisplayVersion(row) ?? ListedDisplayVersion(row) ?? (string.IsNullOrWhiteSpace(row.Installed.InstalledVersion) ? "Unknown" : row.Installed.InstalledVersion);

    // The installer build stays intact for WinGet, identity checks and post-install verification.
    internal static string? ListedDisplayVersion(AppRow row) =>
        row.Catalog.DisplayLatest is { Version: not null, Binding: { ProviderId: WindowsPublisherReleases.Id,
            PackageId: WindowsPublisherReleases.Resolve or WindowsPublisherReleases.WindowsSdk } binding } && binding.Binds(row.Installed)
            ? WindowsPublisherReleases.ListingVersion(binding.PackageId, row.Installed.InstalledVersion) : null;

    private static string? PythonDisplayVersion(AppRow row)
    {
        var app = row.Installed;
        if (app is not { Publisher: "Python Software Foundation", InstallerType: "exe", ConflictingVersions: false }
            || row.Catalog.IdentityConflict || app.HasConflictingKnownChannels
            || WindowsPublisherReleases.PythonVersion(app.Name, app.InstalledVersion) is not { } version) return null;
        if (row.Catalog.DisplayLatest?.Binding is { ProviderId: WindowsPublisherReleases.Id,
            PackageId: WindowsPublisherReleases.Python } publisher && publisher.Binds(app)) return version;
        if (row.Catalog.Latest is { SourceId: ManifestResolver.PublicSourceId, PackageId: PythonWinGetPolicy.Package }
            && PythonWinGetPolicy.Current(app) == version) return version;
        return row.Catalog.NativeBinding is { ProviderId: "winget", SourceId: ManifestResolver.PublicSourceId } native
            && native.Binds(app) && native.PackageId == "Python.Python." + Version.Parse(version).ToString(2) ? version : null;
    }
    public static bool IsIndependentReference(AppRow row) => IsIndependentReference(row, DateTimeOffset.UtcNow);
    public static bool IsIndependentReference(AppRow row, DateTimeOffset now) => !row.IsStale && row.Catalog.VendorTarget is null && !row.Catalog.IdentityConflict && CurrentDisplay(row, now) is { Relation: VersionRelation.Unknown, Binding.IndependentIdentity: true } display
        && !string.IsNullOrWhiteSpace(display.Version) && display.Binding.Binds(row.Installed);
    // A newer Stable reference is a reason to check Firefox itself. Never
    // promote it to a comparable release or an executable update target.
    internal static bool NeedsFirefoxReview(AppRow row, DateTimeOffset now) =>
        HasFirefoxReference(row, now) &&
        NumericReleaseVersion.Compare(row.Catalog.DisplayLatest!.Version, row.Installed.InstalledVersion) == VersionRelation.Greater;

    private static bool HasFirefoxReference(AppRow row, DateTimeOffset now) =>
        row is { Status: AppStatus.UnknownVersion, FollowUp: PreviousUpdate.None, OwnRelease: null,
            Installed: { Channel: null or "", HasConflictingKnownChannels: false, ConflictingVersions: false, FirefoxRelease: null },
            Catalog.DisplayLatest: { Binding: { ProviderId: MozillaReleaseProvider.Id, SourceId: "product-details.mozilla.org",
                PackageId: "firefox-stable", ReleaseChannel: "stable", ComparisonSupported: false } } reference }
        && row.Installed.ObservedChannels.All(channel => channel == "")
        && IsIndependentReference(row, now)
        && row.Catalog.Observations.Any(x => x.Binding.ProviderId == MozillaReleaseProvider.Id
            && x.Binding.PackageId == reference.Binding.PackageId && !x.Binding.ComparisonSupported
            && x.Binding.Binds(row.Installed) && x.CheckedAt == reference.CheckedAt && x.IsFresh(now)
            && x.Relation == VersionRelation.Unknown && x.Version == reference.Version)
        && StorePreferencePolicy.GetOpinion(row, now) is not (StoreCheckOutcome.Current or StoreCheckOutcome.UpdateAvailable);

    public static bool HasVisibleAvailableVersion(AppRow row) => HasVisibleAvailableVersion(row, DateTimeOffset.UtcNow);
    public static bool HasVisibleAvailableVersion(AppRow row, DateTimeOffset now) => StorePreferencePolicy.GetOpinion(row, now) switch {
        StoreCheckOutcome.Current => false,
        StoreCheckOutcome.UpdateAvailable => !string.IsNullOrWhiteSpace(row.Catalog.Store!.OfferedVersion),
        _ => !row.IsStale && (HasNewerObservation(row, now) || IsIndependentReference(row, now)) };
    public static string ComparisonLimit(AppRow row, DateTimeOffset? now = null) => !IsIndependentReference(row, now ?? DateTimeOffset.UtcNow) ? "" : row.Catalog.DisplayLatest!.Binding.ComparisonSupported
        ? "Installed version cannot be compared; comparison unavailable" : "Installed channel unknown; comparison unavailable";
    private static bool UsesPackageUpdateOptions(AppRow row, DateTimeOffset now) => row.Installed.InstallerType == "msix"
        && !string.IsNullOrWhiteSpace(row.Installed.PackageFamilyName) && !IsIndependentReference(row, now)
        && (row.Catalog.Observations.Count == 0 || GetPageAction(row, now)?.Binding.ProviderId == "winget");
    internal static bool StoreConfirmationOnly(AppRow row, DateTimeOffset now) =>
        row.Catalog.Store is { } store && string.IsNullOrWhiteSpace(store.OfferedVersion) && OpensStore(row, now);
    public static bool OpensStore(AppRow row, DateTimeOffset now) =>
        row.FollowUp != PreviousUpdate.Restart && StorePreferencePolicy.GetOpinion(row, now) == StoreCheckOutcome.UpdateAvailable;
    public static bool UsesCreativeCloud(AppRow row, DateTimeOffset now) =>
        !row.IsStale && !row.Catalog.IdentityConflict && AdobeReleases.ProductCode(row.Installed) is not null
        && StorePreferencePolicy.GetOpinion(row, now) is not (StoreCheckOutcome.Current or StoreCheckOutcome.UpdateAvailable)
        && !RowPresentation.CanReviewHere(row, now)
        && (CurrentDisplay(row, now) is { Binding.ProviderId: AdobeReleases.Id, Relation: VersionRelation.Greater }
            || row.Status is AppStatus.Unmatched or AppStatus.UnknownVersion
                && !AppStatusEvaluator.IsStale(row.Catalog, now) && GetPageUri(row, now) is null);

    // Only replace manual release actions. A verified installer or a Store
    // result for this copy always takes precedence over opening a client.
    internal static UpdateClient? LocalClientCandidate(AppRow row, DateTimeOffset now)
    {
        if (row.IsStale || row.Catalog.IdentityConflict || row.OwnRelease is not null ||
            row.FollowUp != PreviousUpdate.None || row.SharedOfficeUpdate || row.SharedRuntimeListedSeparately ||
            row.Status is not (AppStatus.UpdateAvailable or AppStatus.UnknownVersion) ||
            InstalledAppLauncher.Identify(row.Installed) is not { } client ||
            StorePreferencePolicy.GetOpinion(row, now) is StoreCheckOutcome.Current or StoreCheckOutcome.UpdateAvailable ||
            CanReviewHere(row, now) || CanReviewPublisher(row, now)) return null;
        if (client == UpdateClient.Firefox && (HasFirefoxReference(row, now) || UseFirefoxGuide(row, now))) return client;
        // A missing website should not prevent a verified client from opening.
        // Require the release observation itself to match this installation.
        if (IndependentIdentityRules.Resolve(row.Installed).Ambiguous) return null;
        var binding = CurrentDisplay(row, now) is { Relation: VersionRelation.Greater } offer &&
            row.Catalog.Observations.Contains(offer) && HasNewerObservation(row, now)
            ? offer.Binding : GetPageAction(row, now)?.Binding;
        return (client, binding?.ProviderId, binding?.PackageId) switch
        {
            (UpdateClient.Resolve, WindowsPublisherReleases.Id, WindowsPublisherReleases.Resolve) => client,
            (UpdateClient.GHub, WindowsPublisherReleases.Id, WindowsPublisherReleases.GHub) => client,
            (UpdateClient.Edge, DesktopReleases.Id, "Microsoft.Edge") => client,
            (UpdateClient.Edge, "winget", "Microsoft.Edge") or
            (UpdateClient.Chrome, "winget", "Google.Chrome" or "Google.Chrome.EXE") or
            (UpdateClient.Firefox, "winget", "Mozilla.Firefox") when binding.SourceId == ManifestResolver.PublicSourceId &&
                binding == row.Catalog.NativeBinding && row.Catalog.Confidence == MatchConfidence.High => client,
            _ => null
        };
    }

    internal static UpdateClient? LocalClient(AppRow row, DateTimeOffset now) =>
        row.Catalog.LocalAppVerified ? LocalClientCandidate(row, now) : null;

    internal static string ClientLabel(UpdateClient client) => client == UpdateClient.GHub ? "Open G HUB" : $"Open {client}";

    public static string? PublisherAction(AppRow row, DateTimeOffset now) =>
        NeedsFirefoxReview(row, now) ? "Check Firefox" :
        UseFirefoxGuide(row, now) ? "Update guide" :
        GetPageAction(row, now) is { Binding.ProviderId: WindowsPublisherReleases.Id } publisher
            ? publisher.Binding.PackageId switch
            {
                WindowsPublisherReleases.Office or WindowsPublisherReleases.BuildTools => "Update guide",
                WindowsPublisherReleases.NvidiaApp => "NVIDIA site",
                WindowsPublisherReleases.Resolve or WindowsPublisherReleases.WindowsSdk => "Downloads",
                WindowsPublisherReleases.GHub => "Logitech site",
                _ => "Release page"
            }
        : CurrentDisplay(row, now) is { Binding.ProviderId: DesktopReleases.Id } &&
        GetPageAction(row, now) is { Binding.ProviderId: DesktopReleases.Id } page
            ? page.Binding.PackageId switch
            {
                "Git.Git" => "Git for Windows",
                "Bitwarden.Bitwarden" => "Bitwarden site",
                "Oracle.VirtualBox" => "VirtualBox site",
                "Microsoft.Edge" or "Microsoft.PowerToys" or "Microsoft.PowerShell" => "Update guide",
                _ => "Release page"
            } : null;
    public static string PageActionLabel(AppRow row, DateTimeOffset? now = null) => OpensStore(row, now ?? DateTimeOffset.UtcNow)
        ? "Update in Store" : UseWslGuide(row, now ?? DateTimeOffset.UtcNow)
        ? "Update guide" : UsesCreativeCloud(row, now ?? DateTimeOffset.UtcNow) ? "Open Creative Cloud"
        : LocalClient(row, now ?? DateTimeOffset.UtcNow) is { } client ? ClientLabel(client)
        : PublisherAction(row, now ?? DateTimeOffset.UtcNow) is { } label ? label : IsIndependentReference(row, now ?? DateTimeOffset.UtcNow)
        ? row.Catalog.DisplayLatest!.Binding.ComparisonSupported ? "Release reference page" : "Stable reference page"
        : UsesPackageUpdateOptions(row, now ?? DateTimeOffset.UtcNow) ? "Update options"
        : RuntimeArchitecture(row) is { } arch ? $"Microsoft page · {arch}" : "Release page";
    public static string PageActionName(AppRow row, DateTimeOffset? now = null) => StorePreferencePolicy.GetOpinion(row, now ?? DateTimeOffset.UtcNow) == StoreCheckOutcome.UpdateAvailable
        ? $"Open Microsoft Store updates for {row.Installed.Name}"
        : UseWslGuide(row, now ?? DateTimeOffset.UtcNow) ? "Open Microsoft’s instructions for updating WSL"
        : UsesCreativeCloud(row, now ?? DateTimeOffset.UtcNow) ? $"Open Creative Cloud or Adobe’s instructions for {row.Installed.Name}"
        : LocalClient(row, now ?? DateTimeOffset.UtcNow) is { } client ? $"{ClientLabel(client)} to check for updates"
        : NeedsFirefoxReview(row, now ?? DateTimeOffset.UtcNow) ? "Open Mozilla’s instructions to check this copy of Firefox. Release channel unconfirmed."
        : PublisherAction(row, now ?? DateTimeOffset.UtcNow) is { } label ? $"Open {label} in your browser for {row.Installed.Name}"
        : RuntimeArchitecture(row) is { } arch
        ? $"Open Microsoft's Visual C++ download page for {arch}" : IsIndependentReference(row, now ?? DateTimeOffset.UtcNow)
        ? $"Open official {(row.Catalog.DisplayLatest!.Binding.ComparisonSupported ? "release" : "stable release")} reference page in your browser for {row.Installed.Name}; {ComparisonLimit(row, now)}"
        : UsesPackageUpdateOptions(row, now ?? DateTimeOffset.UtcNow)
            ? $"Update options: open the publisher's package page in your browser for {row.Installed.Name}; a catalog package is not confirmation of delivery through your update channel"
            : $"Open the official release page in your browser for {row.Installed.Name}";
    private static bool UseFirefoxGuide(AppRow row, DateTimeOffset now) =>
        !row.IsStale && !row.Catalog.IdentityConflict && !CanReviewHere(row, now)
        && row.Installed.FirefoxRelease?.Matches(row.Installed) == true
        && row.Catalog.Observations.Any(x => x.Binding.ProviderId == MozillaReleaseProvider.Id
            && x.Binding is { PackageId: "firefox-stable", ComparisonSupported: true }
            && x.Binding.Binds(row.Installed) && x.IsFresh(now) && x.Relation == VersionRelation.Greater);
    public static bool HasPageAction(AppRow row, DateTimeOffset now) =>
        !row.SharedOfficeUpdate && !row.SharedRuntimeListedSeparately && row.FollowUp != PreviousUpdate.Restart &&
        !CanReviewPublisher(row, now) && (OpensStore(row, now) || UsesCreativeCloud(row, now) ||
            LocalClient(row, now) is not null || GetPageUri(row, now) is not null);
    public static Uri? GetPageUri(AppRow row, DateTimeOffset now)
    {
        if (row.FollowUp == PreviousUpdate.Restart) return null;
        var store = StorePreferencePolicy.GetOpinion(row, now);
        if (store == StoreCheckOutcome.Current) return null;
        if (store == StoreCheckOutcome.UpdateAvailable) return StorePreferencePolicy.StorePage(row.Catalog.Store);
        if (UseWslGuide(row, now)) return WslGuide;
        if (NeedsFirefoxReview(row, now) || UseFirefoxGuide(row, now)) return FirefoxReleaseEvidence.Guide;
        var action = GetPageAction(row, now);
        if (action is not null) return action.Page;
        // Legacy snapshots have no provider observations; use the same visible action gate.
        return row.Catalog.Observations.Count == 0 && !RowPresentation.CanReviewHere(row, now)
            && HasNewerObservation(row, now) && OfficialPagePolicy.IsActionable(row)
            ? row.Catalog.Link.Uri : null;
    }
    public static OfficialPageAction? GetPageAction(AppRow row, DateTimeOffset now)
    {
        if (row.SharedOfficeUpdate) return null;
        if (StorePreferencePolicy.GetOpinion(row, now) is StoreCheckOutcome.Current or StoreCheckOutcome.UpdateAvailable) return null;
        if (RowPresentation.CanReviewHere(row, now)
            || !(HasNewerObservation(row, now) || IsIndependentReference(row, now))) return null;
        // An update/reference button must use the observation that supports its reason.
        // A separate fresh Equal product page cannot lend currency to an expired Greater.
        return ProviderPagePolicy.GetAction(row, now, observation => CurrentComparison(row, observation, now) && (observation.Relation == VersionRelation.Greater
            || observation == CurrentDisplay(row, now) && IsIndependentReference(row, now)));
    }
    private static bool CurrentServicing(AppRow row, DateTimeOffset now) => !row.IsStale && !AppStatusEvaluator.IsStale(row.Catalog, now)
        && VCRuntimeServicingPolicy.ComparisonVersion(row.Installed, row.Catalog.Latest, row.Catalog.Servicing, now) is not null;
    private static bool CurrentComparison(AppRow row, ReleaseObservation observation, DateTimeOffset now) =>
        observation.Binding.ProviderId != "winget" || row.Catalog.Servicing is null || CurrentServicing(row, now);
    public static bool HasNewerObservation(AppRow row) => HasNewerObservation(row, DateTimeOffset.UtcNow);
    public static bool HasNewerObservation(AppRow row, DateTimeOffset now) => row.OwnRelease is not null
        ? CanReviewOwnUpdate(row, now) : row.SharedRuntimeListedSeparately || StorePreferencePolicy.GetOpinion(row, now) == StoreCheckOutcome.Current ? false
        : StorePreferencePolicy.GetOpinion(row, now) == StoreCheckOutcome.UpdateAvailable ? true : RowPresentation.CanReviewHere(row, now)
        || !row.IsStale && row.Status == AppStatus.UpdateAvailable
        && !row.Catalog.IdentityConflict && !row.Installed.ConflictingVersions
        && (row.Catalog.RuntimeDownload is null || VCRuntimeServicingPolicy.CompareDownload(row.Installed, row.Catalog, now) == VersionRelation.Greater)
        && (row.Catalog.Observations.Count > 0
            ? row.Catalog.Observations.Any(x => x.Binding.Binds(row.Installed) && x.IsFresh(now) && x.Relation == VersionRelation.Greater && CurrentComparison(row, x, now))
            : (row.Catalog.NativeBinding is null || row.Catalog.NativeBinding.Binds(row.Installed))
                && !AppStatusEvaluator.IsStale(row.Catalog, now) && row.Catalog.Relation == VersionRelation.Greater
                && (row.Catalog.Servicing is null || CurrentServicing(row, now)));
    public static bool CanSayUpToDate(AppRow row, DateTimeOffset now) => row.OwnRelease is { } own
        ? !row.IsStale && own.IsFresh(now) && row.Status == AppStatus.NoNewerCatalogVersion : StorePreferencePolicy.GetOpinion(row, now) == StoreCheckOutcome.Current
        || CatalogStatusPresentation.CanSayUpToDate(row, now)
        && row.Catalog.Observations.All(x => x.Binding.Binds(row.Installed) && x.IsFresh(now) && x.Relation == VersionRelation.Equal);
    // Artwork conveys identity only. It does not enable an update or pick a source.
    internal static bool HasOwnIcon(AppRow row, string? packageFamily)
    {
        var app = row.Installed;
        if (row.Catalog.IdentityConflict) return false;
        if (app.InstallerType == "msix")
            return !string.IsNullOrWhiteSpace(packageFamily) &&
                string.Equals(app.PackageFamilyName, packageFamily, StringComparison.OrdinalIgnoreCase) &&
                !app.ConflictingVersions && !app.HasConflictingKnownChannels && !app.IdentityEvidenceIncomplete;
        return IsSetupRegistration(app);
    }

    internal static bool IsDesktopPreview(AppRow row) =>
        row is { Status: AppStatus.Unmatched, IsStale: false, Catalog.IdentityConflict: false, OwnRelease: null,
            Installed: { InstallerType: "exe", ProductCode: not null } }
        && row.Installed.Name.EndsWith(" preview", StringComparison.Ordinal)
        && IsSetupRegistration(row.Installed);

    // Saved rows have no live self-update offer. A registry-only inventory
    // may also have no ProductCode, so require the exact Setup key as evidence.
    private static bool IsSetupRegistration(InstalledApp app)
    {
        const string key = Updates.OwnReleaseScanner.SetupKey;
        return app is { Publisher: "JRFworks", Scope: "machine", InstallerType: null or "exe", ConflictingVersions: false,
                HasConflictingKnownChannels: false, IdentityEvidenceIncomplete: false, PackageFamilyName: null }
            && (app.ProductCode is null || string.Equals(app.ProductCode, key, StringComparison.OrdinalIgnoreCase))
            && Version.TryParse(app.InstalledVersion, out var version) && version is { Build: >= 0, Revision: -1 }
            && (app.Name == $"Upracadabra! {version} preview" || app.Name == "Upracadabra!" ||
                app.Name == $"Upracadabra! version {version}" || app.Name == $"Upracadabra! {version}")
            && app.IdentityEvidence.Count(w => w.Kind == "registry") == 1
            && app.IdentityEvidence.Any(w => w is { Kind: "registry", View: "64" }
                && string.Equals(w.Key, key, StringComparison.OrdinalIgnoreCase) && w.Name == app.Name
                && w.Publisher == app.Publisher && w.Version == app.InstalledVersion && w.Scope == app.Scope);
    }

    private const string NoUpdate = "No update available";
    public static string Status(AppRow row, DateTimeOffset now)
    {
        if(row.IsStale)return "Check needed";
        if (row.OwnRelease is { } own)
            return !own.IsFresh(now) ? "Check needed" : row.Status switch
            {
                AppStatus.UpdateAvailable => "Update",
                AppStatus.NoNewerCatalogVersion or AppStatus.InstalledNewer or AppStatus.Unmatched => NoUpdate,
                _ => "Check unavailable"
            };
        if(row.SharedRuntimeListedSeparately)return "Shared runtime";
        if (row.FollowUp == PreviousUpdate.Restart) return "Restart required";
        if (row.FrameworkRelease is not null) return NoUpdate;
        var store = StorePreferencePolicy.GetOpinion(row, now);
        if (store == StoreCheckOutcome.Current) return NoUpdate;
        if (store == StoreCheckOutcome.UpdateAvailable) return "Update in Store";
        if (row.SharedOfficeUpdate) return "Included in Office update";
        if (row.Status == AppStatus.NoNewerDownload) return NoUpdate;
        if (LocalClient(row, now) is { } client) return ClientLabel(client);
        if (NeedsFirefoxReview(row, now)) return "Check Firefox";
        if (CanReviewPublisher(row, now)) return "Update";
        if (!RowPresentation.CanReviewHere(row, now) && (row.Catalog.Observations.Count > 0 || row.Catalog.NativeBinding is not null))
            row = AppStatusEvaluator.Evaluate(row.Installed, row.Catalog, now);
        if (IsDesktopPreview(row)) return "Local preview";
        if (row.Status == AppStatus.Unmatched && AdobeReleases.ProductCode(row.Installed) is not null) return "Creative Cloud";
        if (row.Status == AppStatus.Unmatched && InstalledComponent.Identify(row.Installed) is { } part)
            return part.Owner == "App framework" ? NoUpdate : part.Owner;
        if (CurrentDisplay(row, now) is { Binding.ProviderId: AdobeReleases.Id } adobe)
        {
            if (adobe.Relation == VersionRelation.Greater) return "New Adobe release";
            if (adobe.Relation is VersionRelation.Equal or VersionRelation.Less) return NoUpdate;
        }
        if (UsesCreativeCloud(row, now)) return "Check in Creative Cloud";
        if (row.Status == AppStatus.Unmatched && row.Catalog.Store is { IsCached: false, DesktopIssue: { } issue })
            return issue == DesktopCatalogIssue.TermsRequired ? "Store approval needed" : "Store check unavailable";
        var status = UpdateDistribution.IsStore && row.Catalog.VendorTarget?.Binds(row.Installed, now) == true ? "Update in Firefox"
            : RowPresentation.CanReviewHere(row, now) ? "Update"
            : CurrentServicing(row, now) && row.Catalog.Relation is VersionRelation.Equal or VersionRelation.Less ? NoUpdate
            : row.Catalog.InstalledCopy is { State: InstalledCopyState.Failed } && !HasNewerObservation(row, now) ? "Check failed"
            : row.Catalog.DisplayLatest is { } display && !display.Binding.Binds(row.Installed) ? "Not checked"
            : CanSayUpToDate(row, now) ? NoUpdate : row.Status switch {
            AppStatus.UpdateAvailable => RowPresentation.CanReviewHere(row, now) ? "Update" : "Newer release",
            AppStatus.NoNewerCatalogVersion or AppStatus.InstalledNewer => NoUpdate,
            AppStatus.Unmatched => "No verified source", AppStatus.Ambiguous => "Multiple matches",
            AppStatus.UnknownVersion => "Version unverified", AppStatus.CheckFailed => "Check failed", _ => "Not checked" };
        return status + (row.NoCompatibleInstaller ? "\nNative applicability needs review" : "");
    }
    public static string VersionTip(AppRow row) => VersionTip(row, DateTimeOffset.UtcNow);
    public static string VersionTip(AppRow row, DateTimeOffset now) => row.OwnRelease is not null || row.FrameworkRelease is not null
        ? RowDetailsFormatter.Summary(row, now) : AutomaticUpdateReason(row,now)+"\n" + (row.Catalog.VendorTarget is {} vendor ? $"Mozilla update target: {vendor.Version}; proven Release / x64 / en-US\n" : "") + $"Installed: {InstalledVersion(row)}\n{(row.Catalog.DisplayLatest is not null && CurrentDisplay(row, now) is null ? "Historical observation" : "Latest observed")}: {row.Catalog.DisplayLatest?.Version ?? row.Catalog.Latest?.Version ?? "Unknown"} ({row.Catalog.DisplayLatest?.Binding.ProviderId ?? "winget"})\nNative update target: {(row.Catalog.PythonSetup is null && row.Catalog.VendorTarget is null && RowPresentation.CanReviewHere(row,now) ? SelectedExecutionTarget.For(row)?.Version ?? "unavailable" : "unavailable")}\nChannel: {row.Catalog.Latest?.Channel ?? "unresolved"}; installed architecture: {row.Installed.Architecture ?? "unknown"}"
        + (RowPresentation.BlockReasonHere(row) is {} reason ? "\n" + reason : "")
        + (row.Catalog.InstalledCopy is { State: not InstalledCopyState.Exact } copy ? "\n" + copy.Reason : "")
        + (IsIndependentReference(row, now) ? "\n" + ComparisonLimit(row, now) : "") + (row.Catalog.Latest?.IsApplicable == false ? "\n" + GenericPreviewAdvisory : "")
        + (row.Status switch { AppStatus.Unmatched=>"\nNo reliable catalog match was found.",AppStatus.UnknownVersion=>"\nThe installed version could not be compared reliably.",AppStatus.NoNewerCatalogVersion=>"\nNo newer release was found; this alone does not verify equality.",_=>"" });
    // Presentation only: eligibility and point-of-use native validation remain authoritative.
    public static string AutomaticUpdateReason(AppRow row, DateTimeOffset now)
    {
        if (row.SharedRuntimeReason is { } reason) return reason;
        if (row.FrameworkRelease is not null) return "This Windows App Runtime build matches the catalog release.";
        var store = StorePreferencePolicy.GetOpinion(row, now);
        if (store == StoreCheckOutcome.Current) return StorePreferencePolicy.CurrentReason;
        if (store == StoreCheckOutcome.UpdateAvailable) return StorePreferencePolicy.OfferReason;
        if (row.FollowUp == PreviousUpdate.Restart) return "Restart Windows before retrying this installation.";
        if (row.FollowUp == PreviousUpdate.ReviewIndividually)
            return "Check this app before retrying. Its previous update needs individual review.";
        if (CanReviewPublisher(row, now) || LocalClient(row, now) is not null) return RowDetailsFormatter.NextStep(row, now);
        if (AppUpdateEligibility.InstallerRestriction(row) is { } restriction) return restriction;
        if (row.Catalog.PythonSetup is not null && CanReviewHere(row, now))
            return "Update individually with Python Setup. This installation is shared by all users.";
        if (RowPresentation.CanReviewHere(row,now)) return AppUpdateEligibility.CanBatch(row,now)
            ? "An automatic update is available for this installation."
            : "Update individually so WinGet can check the installer for this copy.";
        if (row.Status == AppStatus.NoNewerDownload) return "Microsoft’s download is no newer than the installed runtime.";
        if (row.Catalog.RuntimeDownload is not null && row.Status == AppStatus.UnknownVersion)
            return "We couldn’t verify the version available from Microsoft. Select Check now to try again.";
        // IsStale also protects changed installations and unresolved checks; it is not proof of age expiry.
        if (now-row.Catalog.CheckedAt>TimeSpan.FromHours(24)
            || row.Catalog.Latest?.SourceUpdatedAt is {} updated && now-updated>TimeSpan.FromHours(24))
            return "This update information has expired. Select Check now.";
        if (CurrentServicing(row, now))
            return row.Catalog.Relation is VersionRelation.Equal or VersionRelation.Less
                ? "A newer Visual C++ runtime is already installed for this entry."
                : "The installed Visual C++ runtime components are older than the catalog release.";
        if (row.Catalog.InstalledCopy?.State==InstalledCopyState.Failed || row.Catalog.Outcome==CheckOutcome.Failed)
            return "The installed update check failed. Select Check now to try again.";
        if (row.IsStale || AppStatusEvaluator.IsStale(row.Catalog,now))
            return "Select Check now to verify this installation.";
        if (FirefoxPrivacyPolicy.BlocksNative(row)) return FirefoxPrivacyPolicy.BlockedReason;
        if (row.Catalog.IdentityConflict || row.Installed.IdentityEvidenceIncomplete || row.Installed.HasConflictingKnownChannels)
            return "We couldn’t match this installation. Select Check now to try again.";

        if (!row.Catalog.CandidatesComparable && WindowsAppRuntimeVersionPolicy.RequiredSeries(row.Installed) is not null)
            return "No update could be confirmed: Windows and the catalog use different version formats for this framework.";
        if (IsIndependentReference(row,now)) return row.Catalog.DisplayLatest!.Binding.ComparisonSupported
            ? "This release is a reference; the installed version could not be compared."
            : "This release is a reference; the installed channel is unknown.";
        if (!HasNewerObservation(row, now) && row.Catalog.Relation == VersionRelation.Less)
            return "The installed version is newer than the catalog entry. The catalog may be behind the publisher.";
        if (!HasNewerObservation(row, now) && row.Catalog.Relation == VersionRelation.Equal && !CanSayUpToDate(row, now))
            return "No newer release was found in the catalog.";
        if (!HasNewerObservation(row, now) && row.Catalog.Relation == VersionRelation.Unknown && row.Catalog.InstalledCopyUnresolved)
            return "An update could not be confirmed from the available information.";
        var release=row.Catalog.Latest;var copy=row.Catalog.InstalledCopy;
        if (copy is not null && release is not null && copy.Binds(row.Installed,release) && copy.State==InstalledCopyState.DifferentCopy)
            return "The catalog result belongs to a different installed copy.";
        if (release is not null && row.Installed.Channel is {} channel && release.Channel is {} targetChannel && channel!=targetChannel)
            return "The installed and catalog channels do not match.";
        if (copy is { State: InstalledCopyState.Exact, UpdateAssessment: null }
            && UsesPackageUpdateOptions(row, now) && HasNewerObservation(row, now))
            return "The catalog lists a newer package. Check the publisher's update options; an automatic update target has not been confirmed.";
        if (copy?.UpdateAssessment is {} assessment && release is not null && assessment.Binds(row.Installed,copy,release,now))
            return assessment.IsUpdateAvailable switch {
                false => "WinGet does not offer an automatic update for this installation.",
                null => "WinGet could not confirm whether this installation has an automatic update.",
                _ => "WinGet has not confirmed a supported automatic update target for this installation." };
        if (copy?.UpdateAssessment is {} old && (now-old.ObservedAt>TimeSpan.FromHours(24) || old.SourceUpdatedAt is {} source && now-source>TimeSpan.FromHours(24)))
            return "This update information has expired. Select Check now.";
        return "WinGet hasn’t confirmed an automatic update for this installation. Select Check now to try again.";
    }
    public static string ReviewDetails(AppUpdateReview review)
    {
        var app = review.Row.Installed; var release = SelectedExecutionTarget.For(review.Row);
        if (review.Row.Catalog.PythonSetup is { } python)
            return $"{review.Publisher}\nPython {python.Version} (64-bit) for all users\nSource: python.org\nInstaller checksum from WinGet\nSHA-256: {python.Sha256}";
        if (PythonWinGetPolicy.ReviewedPatch(review))
            return $"{review.Publisher}\nPython {release!.Version} (64-bit) for all users\nSource: Microsoft WinGet\nPackage: {release.PackageId}\nPython Setup will keep your current installation settings.";
        if (review.MaterialEffects is {} effects)
            return $"Publisher: {review.Publisher}\nSource: {release?.SourceId}\nTarget: {release?.Version}\nInstallation: {effects.Installation}\nWindows administrator approval: {(review.RequiresAdministratorApproval?"required":"not requested")}\n{effects.Details}";
        var text = $"Publisher: {review.Publisher}\nPackage: {release?.PackageId ?? "unresolved"}\nSource: Microsoft WinGet ({release?.SourceId ?? "unresolved"})\nTarget: {release?.Version ?? "unavailable"}; channel: {(release?.Channel is null ? "unknown" : release.Channel.Length == 0 ? "default" : release.Channel)}\nInstalled scope: {app.Scope ?? "unknown"}; Installed architecture: {app.Architecture ?? "unknown"}; installed type: {app.InstallerType ?? "unknown"}\nInstance: {app.Identity}\nProductCode: {app.ProductCode ?? "unknown"}; package family: {app.PackageFamilyName ?? "unknown"}";
        if(review.Row.Catalog.NativeTargetProof is {} proof&&proof.CatalogGreatest.Version!=proof.SelectedTarget.Version)text+=$"\nSelected for this installation: {proof.SelectedTarget.Version}; catalog latest: {proof.CatalogGreatest.Version}.";
        return review.SelectionMode == NativeSelectionMode.NativeInstalledAwareV1
            ? text + "\nSelection policy: NativeInstalledAwareV1. WinGet chooses the installer using installed and user-intent applicability rules.\nInstaller variant: selected by WinGet at execution; this review does not promise an architecture or installer type. Unknown installed architecture remains unknown.\nThe exact native target, instance, known facts and terms are checked again. A successful native result requires verification of the intended installation; MSI ProductCode changes may remain unverified."
            : text + "\nSelection policy: unspecified. Installer selection has not been established by this review.";
    }
}
