using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Refresh;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Numerics;
using System.IO;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Store;

namespace Upracadabra.App;

public enum AppSortColumn { Name, Status, InstalledVersion, AvailableVersion }
public sealed partial class MainWindowViewModel(RefreshCoordinator coordinator, SnapshotCache? cache = null, TimeProvider? timeProvider = null, IDependencyReconciliation? dependency = null, Func<TimeSpan,CancellationToken,Task>? reconciliationDelay = null, IDesktopStoreChecks? desktopStore = null,
    IUpdateAttemptJournal? attempts = null) : INotifyPropertyChanged
{
    internal Func<Core.Inventory.InstalledApp, bool>? VerifyClient { get; init; }
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private AppSnapshot? snapshot;
    private IReadOnlyList<AppRow> overview = [];
    private IReadOnlyList<AppRow> primaryApps = [];
    private bool showAdditionalApps;
    public int RegistrationCount => snapshot?.Rows.Count ?? 0;
    private IReadOnlyList<AppRow>? visibleProjection;
    private Dictionary<string,AppRow> rowsByKey=new(StringComparer.Ordinal);
    private string searchText = "";
    private bool updatesOnly = true;
    private string? selectedKey;
    private AppSortColumn sortColumn = AppSortColumn.Name;
    private bool sortDescending;
    private CancellationTokenSource? refreshCancellation;
    private long refreshGeneration;
    private string? cacheRecoveryIssue;
    private string? dependencyRefreshIssue;
    public event PropertyChangedEventHandler? PropertyChanged;
    public string SearchText { get => searchText; set { if (searchText == value) return; searchText = value ?? ""; Changed(); Changed(nameof(VisibleApps)); Changed(nameof(EmptyMessage)); Changed(nameof(CanClearSearch)); Changed(nameof(HasVisibleSelection)); } }
    public bool UpdatesOnly
    {
        get => updatesOnly;
        set
        {
            if (updatesOnly == value) return;
            updatesOnly = value;
            Changed();
            Changed(nameof(AllApps));
            Changed(nameof(ShowInventoryOptions));
            Changed(nameof(VisibleApps));
            Changed(nameof(EmptyMessage));
            Changed(nameof(HasVisibleSelection));
        }
    }
    public bool AllApps { get => !updatesOnly; set { if (value) UpdatesOnly = false; } }
    // This switch only changes the All apps projection. Keep the scan,
    // installation identities and update plan independent of it.
    public bool ShowAdditionalApps
    {
        get => showAdditionalApps;
        set
        {
            if (showAdditionalApps == value) return;
            showAdditionalApps = value;
            if (AllApps) visibleProjection = null;
            Changed();
            Changed(nameof(AllAppsCount));
            Changed(nameof(AppsTabName));
            if (!AllApps) return;
            if (!value && SelectedRow is { } selected && !primaryApps.Contains(selected, ReferenceEqualityComparer.Instance))
                SelectedKey = null;
            Changed(nameof(VisibleApps));
            Changed(nameof(EmptyMessage));
            Changed(nameof(HasVisibleSelection));
        }
    }
    private IReadOnlyList<AppRow> BrowsableApps => ShowAdditionalApps ? overview : primaryApps;
    public int AllAppsCount => BrowsableApps.Count;
    public bool ShowInventoryOptions => AllApps && !ShowingSavedList && overview.Count != primaryApps.Count;
    private bool IsPrimaryApp(AppRow row, DateTimeOffset now)
    {
        // A saved inventory deliberately has no live comparison evidence.
        // Keep it usable, along with failed checks and unfinished installs.
        if (ShowingSavedList || row.IsStale || row.FollowUp != PreviousUpdate.None || row.OwnRelease is not null ||
            RowPresentation.IsDesktopPreview(row) ||
            row.Status is AppStatus.CheckFailed or AppStatus.NotChecked) return true;
        if (row.SharedRuntimeListedSeparately || row.SharedOfficeUpdate) return false;
        if (row.Status == AppStatus.UpdateAvailable || RowPresentation.NeedsFirefoxReview(row, now) ||
            RowPresentation.UsesCreativeCloud(row, now)) return true;
        return !IsUnverified(row) && row.FrameworkRelease is null
            && Core.Inventory.InstalledComponent.Identify(row.Installed) is null;
    }

    public string? SelectedKey { get => selectedKey; set { if (selectedKey == value) return; selectedKey = value; Changed(); Changed(nameof(SelectedRow)); Changed(nameof(HasVisibleSelection)); } }
    public AppRow? SelectedRow => SelectedKey is { } key&&rowsByKey.TryGetValue(key,out var row)?row:null;
    public bool HasVisibleSelection=>SelectedRow is { } row && VisibleApps.Any(x=>RowKey(x)==RowKey(row));
    public IReadOnlyList<AppRow> DetectedUpdates=>snapshot?.Rows.Where(IsListedUpdate).ToArray()??[];
    public bool TryResolveCompatibilityRow(Upracadabra.Core.AppUpdates.CompatibilityDecision decision,out AppRow? current)
    {
        ReevaluateFreshness();current=null;
        if(RefreshOperationActive||IsRefreshing||IsUpdatingApp||snapshot is null)return false;
        var exact=snapshot.Rows.Where(row=>RowKey(row)==decision.InstanceKey).Take(2).ToArray();
        if(exact.Length!=1||exact[0].Status!=AppStatus.UpdateAvailable||!exact[0].Catalog.CandidatesComparable
            ||exact[0].Catalog.Relation!=VersionRelation.Greater||!decision.Binds(exact[0],decision.Goal,clock.GetUtcNow()))return false;
        current=exact[0];return true;
    }
    private int updateCommandActive;
    private bool ownUpdateBusy;
    internal Updates.OwnReleaseScanner? OwnScanner { get; set; }

    internal bool CanReviewOwnUpdate(AppRow row) =>
        AreUpdateActionsEnabled && !ShowingSavedList && !RefreshOperationActive &&
        rowsByKey.TryGetValue(RowKey(row), out var current) && ReferenceEquals(current, row)
        && OwnScanner?.Authorizes(row, clock.GetUtcNow()) == true;

    internal AppRow? OwnUpdateRow => snapshot?.Rows.FirstOrDefault(CanReviewOwnUpdate);
    public bool HasUpdateCommand=>Volatile.Read(ref updateCommandActive)!=0;
    public bool AreUpdateActionsEnabled=>(!RefreshOperationActive||refreshPublishing)&&!IsRefreshing&&!IsUpdatingApp&&!HasUpdateCommand&&!ownUpdateBusy&&!dependencyChecking&&!completionRefreshRunning;
    public IReadOnlyList<AppRow> AutomaticUpdateQueue => snapshot?.Rows.Where(row =>
        row.OwnRelease is null && !row.SharedRuntimeListedSeparately && (!NativeReadsPaused || row.Catalog.VendorTarget is not null)
        && AppUpdateEligibility.CanBatch(row,clock.GetUtcNow())).ToArray() ?? [];
    public int AutomaticUpdateCount => AutomaticUpdateQueue.Count;
    public bool CanStartBatch=>AutomaticUpdateCount>=2 && AreUpdateActionsEnabled;
    public IDisposable? TryBeginUpdateCommand()
    {
        if(!AreUpdateActionsEnabled||Interlocked.CompareExchange(ref updateCommandActive,1,0)!=0)return null;
        UpdateActionStateChanged();return new UpdateCommandLease(this);
    }
    private sealed class UpdateCommandLease(MainWindowViewModel owner):IDisposable
    {
        private MainWindowViewModel? current=owner;
        public void Dispose()
        {
            var target=Interlocked.Exchange(ref current,null);if(target is null)return;
            Volatile.Write(ref target.updateCommandActive,0);target.UpdateActionStateChanged();target.QueueActivationRefresh();
        }
    }
    public void SetOwnUpdateBusy(bool value)
    {if(ownUpdateBusy==value)return;ownUpdateBusy=value;UpdateActionStateChanged();if(!value)QueueActivationRefresh();}
    private void UpdateActionStateChanged()
    {Changed(nameof(HasUpdateCommand));Changed(nameof(AreUpdateActionsEnabled));Changed(nameof(AutomaticUpdateQueue));Changed(nameof(AutomaticUpdateCount));Changed(nameof(CanStartBatch));}
    public bool TryGetProductPageUri(string key,out Uri? uri)
    {
        ReevaluateFreshness();uri=null;if(!AreUpdateActionsEnabled)return false;var row=snapshot?.Rows.FirstOrDefault(x=>RowKey(x)==key);
        uri=row is null?null:AppDetailsAction.ProductPage(row,clock.GetUtcNow());return uri is not null;
    }
    public bool IsRefreshing { get; private set; }
    public bool IsUpdatingApp { get; private set; }
    public void SetAppUpdateBusy(bool value) { IsUpdatingApp = value; Changed(nameof(IsUpdatingApp)); UpdateActionStateChanged(); Changed(nameof(VisibleApps));if(!value)QueueActivationRefresh(); }
    public bool CanApplyUpdate(AppRow row)
    {
        ReevaluateFreshness();
        var current = snapshot?.Rows.FirstOrDefault(item => RowKey(item) == RowKey(row));
        return AreUpdateActionsEnabled && current is not null
            && current.Installed == row.Installed && current.Catalog.Latest == row.Catalog.Latest && current.Catalog.VendorTarget == row.Catalog.VendorTarget
            && current.Catalog.PythonSetup == row.Catalog.PythonSetup
            && (!NativeReadsPaused||current.Catalog.VendorTarget is not null)
            && RowPresentation.CanReviewHere(current, clock.GetUtcNow());
    }
    // This preference applies only to a deliberate Update click on a current row.
    // A plan can also contain just one app, but its Review button always means review.
    internal bool CanStartDirectly(AppRow row) =>
        !Options.ConfirmIndividualUpdates && !ShowingSavedList && !RefreshOperationActive &&
        row.FollowUp == PreviousUpdate.None && !row.IsStale && row.Status == AppStatus.UpdateAvailable &&
        snapshot is not null && rowsByKey.TryGetValue(RowKey(row), out var current) && ReferenceEquals(row, current) &&
        snapshot.Rows.Count(item => RowKey(item) == RowKey(row)) == 1 &&
        VisibleApps.Any(item => ReferenceEquals(item, row));

    internal bool CanStartPreparedUpdate(AppRow clicked, AppUpdateReview review)
    {
        if (!CanStartDirectly(clicked) || review.SourceConsentRequired || review.SourceAgreements.Count != 0 ||
            review.PackageAgreements.Count != 0 || review.MaterialEffects is not null || review.MaterialConsent is not null ||
            review.FirefoxPrivacy is not null || review.VendorReceipt is not null || clicked.Catalog.VendorTarget is not null)
            return false;
        var now = clock.GetUtcNow();
        if (!RowPresentation.CanReviewHere(clicked, now) ||
            !NativeUpdatePolicy.SameTarget(SelectedExecutionTarget.For(clicked), SelectedExecutionTarget.For(review.Row)))
            return false;

        // Native preparation may fill in unknown facts, but must prove the exact
        // installed copy and the target that was on screen. Unknown routes stop here.
        return review.SelectionMode switch
        {
            NativeSelectionMode.NativeInstalledAwareV1 =>
                clicked.Catalog.PythonSetup is null && NativeUpdatePolicy.IsValidInitialSelection(clicked, review, now),
            NativeSelectionMode.PythonSetupV1 =>
                clicked.Catalog.PythonSetup is not null && ReferenceEquals(clicked, review.Row),
            _ => false
        };
    }

    public const string RefreshCancelledMessage = "Refresh cancelled";
    private bool refreshCancelledNoticeVisible;
    private long refreshCancelledNoticeGeneration;
    public bool ShowRefreshCancelledNotice => refreshCancelledNoticeVisible && RefreshMessage == RefreshCancelledMessage && !RefreshOperationActive;
    private void SetRefreshCancelledNotice(bool visible)
    {
        var generation = ++refreshCancelledNoticeGeneration;
        refreshCancelledNoticeVisible = visible;
        Changed(nameof(ShowRefreshCancelledNotice));
        if (visible) _ = ExpireRefreshCancelledNoticeAsync(generation);
    }
    private async Task ExpireRefreshCancelledNoticeAsync(long generation)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(5), clock, dependencyLifetime.Token); }
        catch (OperationCanceledException) { return; }
        if (dependencyClosed || generation != refreshCancelledNoticeGeneration) return;
        refreshCancelledNoticeVisible = false;
        Changed(nameof(ShowRefreshCancelledNotice));
    }
    public string RefreshMessage { get; private set; } = "Ready";
    public IReadOnlyList<string> CoverageWarnings => (snapshot?.CoverageWarnings ?? []).Concat(cacheRecoveryIssue is null?[]:[cacheRecoveryIssue]).Concat(dependencyRefreshIssue is {} issue?[issue]:NativeReadsPaused?[RefreshMessage]:[]).Concat(activationRefreshIssue is null?[]:[activationRefreshIssue]).Concat(completionRefreshIssue is null?[]:[completionRefreshIssue]).ToArray();
    private static bool IsUnverified(AppRow row) => row.IsStale || row.Status is AppStatus.Unmatched or AppStatus.Ambiguous
        or AppStatus.CheckFailed or AppStatus.NotChecked || row.Status == AppStatus.UnknownVersion && row.FrameworkRelease is null;
    public int UnresolvedCount => overview.Count(IsUnverified);
    internal bool HasUpdateResults => overview.Any(row => !row.IsStale && row.Status is
        AppStatus.UpdateAvailable or AppStatus.NoNewerCatalogVersion or AppStatus.InstalledNewer or AppStatus.NoNewerDownload);
    public IReadOnlyDictionary<string, int> UnresolvedReasons => overview.Where(IsUnverified)
        .GroupBy(row => row switch
        {
            { Status: AppStatus.CheckFailed } => "Check failed",
            { IsStale: true } or { Status: AppStatus.NotChecked } => "Needs a new check",
            { OwnRelease: not null } => "No published release",
            _ when RowPresentation.IsDesktopPreview(row) => "Local preview",
            { Status: AppStatus.Unmatched } when Core.Inventory.InstalledComponent.Identify(row.Installed) is { } component
                => component.IsHardware ? "Device software" : "Windows or app components",
            _ when string.IsNullOrWhiteSpace(row.Installed.InstalledVersion)
                || row.Installed.InstalledVersion.Equals("unknown", StringComparison.OrdinalIgnoreCase) => "Missing installed version",
            { Status: AppStatus.UnknownVersion, Catalog.DisplayLatest.Binding: {
                IndependentIdentity: true, ComparisonSupported: false } } => "Release channel unconfirmed",
            { Status: AppStatus.Ambiguous or AppStatus.UnknownVersion } => "Unclear version or edition",
            _ => "No matching source"
        }).OrderByDescending(group => group.Count()).ToDictionary(group => group.Key, group => group.Count());
    public string UpdatesBadge => ShowingSavedList || snapshot is null ? "–" : UpdatesListCount.ToString();
    public string AllAppsCaption => ShowingSavedList ? "Saved a_pps" : "All a_pps";
    public string AppsTabName => (ShowingSavedList ? "Saved apps " : "All apps ") + AllAppsCount;
    public string UpdatesTabName => ShowingSavedList || snapshot is null ? "Updates, scan needed"
        : ReviewCount == 0 ? $"Updates {UpdateCount}" : $"Updates {UpdateCount}, {ReviewCount} to check";
    public int ReviewCount => !ShowingSavedList ? snapshot?.Rows.Count(IsReview) ?? 0 : 0;
    public int UpdatesListCount => UpdateCount + ReviewCount;
    private bool IsReview(AppRow row) => !row.SharedOfficeUpdate && !row.SharedRuntimeListedSeparately
        && RowPresentation.NeedsFirefoxReview(row, clock.GetUtcNow());
    private bool InUpdatesTab(AppRow row) => IsListedUpdate(row) || !ShowingSavedList && IsReview(row);
    public int UpdateCount => snapshot?.Rows.Count(IsListedUpdate) ?? 0;
    private bool IsListedUpdate(AppRow row) => row.OwnRelease is not null
        ? !ShowingSavedList && RowPresentation.CanReviewOwnUpdate(row, clock.GetUtcNow())
        : !ShowingSavedList && !row.SharedOfficeUpdate && !row.SharedRuntimeListedSeparately && row.Status == AppStatus.UpdateAvailable
        && (row.Catalog.Observations.Count == 0 && row.Catalog.NativeBinding is null && row.Catalog.Store is null
            && row.Catalog.RuntimeDownload is null || RowPresentation.HasNewerObservation(row, clock.GetUtcNow()));
    public int TotalCount => overview.Count;
    public string CoverageSummary { get; private set; } = "";
    public bool DesktopStoreEnabled => Options.CheckStore && desktopStore?.Enabled == true;
    internal Func<DesktopStoreTerms, CancellationToken, Task<bool>>? ReviewStoreTerms { get; set; }
    private string? storeSetupIssue;
    public ScanOptions Options => coordinator.Preferences.Current;
    public ScanTimings? LastTimings => coordinator.LastTimings is { } timings && snapshot?.StartedAt == timings.StartedAt ? timings : null;
    public ScanTally? CurrentTally => RefreshPhaseMessage switch
    {
        "Comparing installed and available versions..." when IsRefreshing => coordinator.Tally,
        "Checking Microsoft Store updates..." when IsRefreshing => coordinator.StoreTally,
        "Checking desktop apps with Microsoft Store..." when IsRefreshing => desktopStore?.Tally,
        _ => null
    };
    internal bool TrySaveOptions(ScanOptions options) =>
        !dependencyClosed && !RefreshOperationActive && AreUpdateActionsEnabled && SavePreferences(options);

    private bool SavePreferences(ScanOptions options)
    {
        if (options == Options) return true;
        var storeChanged = options.CheckStore != Options.CheckStore;
        try
        {
            if (storeChanged && !options.CheckStore) desktopStore?.Disable();
            coordinator.Preferences.Save(options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        if (storeChanged)
        {
            storeSetupIssue = null;
            if (!options.CheckStore && snapshot is { } prior && !ShowingSavedList)
            {
                // Invalidate actions that depended on a Store decision. Do not
                // silently switch those installations to a different installer.
                var now = clock.GetUtcNow();
                var rows = prior.Rows.Select(row => row.Catalog.Store is null ? row : row with
                {
                    Catalog = row.Catalog with { Store = null },
                    IsStale = row.IsStale || StorePreferencePolicy.GetOpinion(row, now) != StoreCheckOutcome.Unknown,
                    Status = StorePreferencePolicy.GetOpinion(row, now) != StoreCheckOutcome.Unknown ? AppStatus.NotChecked : row.Status
                }).ToArray();
                var warnings = prior.CoverageWarnings.Where(w => w != storeWarning).ToArray();
                SetSnapshot(prior with { Rows = rows, CoverageWarnings = warnings, StoreList = null });
            }
            Changed(nameof(DesktopStoreEnabled));
        }
        Changed(nameof(Options));
        Changed(nameof(EmptyMessage));
        return true;
    }
    private string? storeWarning;
    public IReadOnlyList<string> MainWarnings => CoverageWarnings.Where(w => w != storeWarning).ToArray();
    public bool PartialStoreScan => Options.CheckStore && !ShowingSavedList && snapshot is { } scan &&
        (storeSetupIssue is not null || scan.StoreList is { Listed: null } || scan.Rows.Any(row =>
            row.Catalog.Store is { IsCached: false, Outcome: StoreCheckOutcome.Failed, TimedOut: true }));
    public string StoreLimits
    {
        get
        {
            if (storeSetupIssue is not null) return storeSetupIssue;
            if (snapshot is null || !Options.CheckStore) return "";
            var missing = snapshot.Rows.Select(row => row.Catalog.Store)
                .Where(s => s is { IsCached: false, Outcome: StoreCheckOutcome.Unsupported or StoreCheckOutcome.Failed }).ToArray();
            var skipped = missing.Count(s => s!.DesktopIssue == DesktopCatalogIssue.TermsRequired);
            var timedOut = missing.Count(s => s!.TimedOut);
            var unavailable = missing.Length - skipped - timedOut;
            var lines = new List<string>();
            if (snapshot.StoreList is { } list)
            {
                var now = clock.GetUtcNow();
                var verified = snapshot.Rows.Where(r => StoreScanValidation.IsPackagedOffer(r)
                    && StorePreferencePolicy.GetOpinion(r, now) == StoreCheckOutcome.UpdateAvailable).ToArray();
                int listed = verified.Count(r => r.Catalog.Store!.FromPendingList);
                int individual = verified.Length - listed;
                string? origin = list.Listed switch
                {
                    null => "list unavailable",
                    int count when count > listed => $"matched {listed} of {count} listed",
                    _ => individual > 0 ? $"{listed} listed" : null
                };
                if (individual > 0) origin += $", {individual} found individually";
                var message = $"{verified.Length} Store {(verified.Length == 1 ? "update" : "updates")} confirmed";
                lines.Add(origin is null ? message : message + " · " + origin);
            }
            if (skipped > 0) lines.Add($"Store matching needs approval for {skipped} desktop {(skipped == 1 ? "app" : "apps")}.");
            if (unavailable > 0) lines.Add($"{unavailable} Store {(unavailable == 1 ? "check" : "checks")} unavailable.");
            if (timedOut > 0) lines.Add($"{timedOut} Store {(timedOut == 1 ? "check" : "checks")} timed out. Select Check now to try again.");
            else if (PartialStoreScan) lines.Add("Select Check now to retry the Store list.");
            return string.Join("\n", lines);
        }
    }
    private string DescribeCoverage()
    {
        if (snapshot is null || !Options.CheckStore || storeSetupIssue is not null ||
            snapshot.StoreList is null && snapshot.Rows.All(r => r.Catalog.Store is null)) return "";
        var now = clock.GetUtcNow();
        var packages = snapshot.Rows.Where(r => r.Installed.InstallerType == "msix" && r.Installed.PackageFamilyName is not null).ToArray();
        var checkedCount = packages.Count(r => Upracadabra.Core.Store.StorePreferencePolicy.GetOpinion(r, now)
            is Upracadabra.Core.Store.StoreCheckOutcome.Current or Upracadabra.Core.Store.StoreCheckOutcome.UpdateAvailable);
        var packaged = packages.Length == 0 ? "" : $"Packaged {checkedCount} of {packages.Length}";
        if (!DesktopStoreEnabled) return packaged;
        var desktop = DesktopStorePolicy.Candidates(snapshot, now);
        var verified = desktop.Count(r => StorePreferencePolicy.GetOpinion(r, now)
            is StoreCheckOutcome.Current or StoreCheckOutcome.UpdateAvailable);
        if (desktop.Length == 0) return packaged;
        var status = desktop.Any(r => r.Catalog.Store?.DesktopIssue == DesktopCatalogIssue.TermsRequired)
            ? "Desktop checks need Microsoft’s terms"
            : $"Desktop {verified} of {desktop.Length}";
        return packages.Length == 0 ? status : $"{status}  ·  {packaged}";
    }

    private async Task<bool> PrepareStoreAsync(CancellationToken token)
    {
        storeSetupIssue = null;
        if (!Options.CheckStore || desktopStore is null) return Options.CheckStore;
        SetRefreshPhase("Checking Microsoft Store terms…");
        try
        {
            var ready = await desktopStore.PrepareAsync(terms =>
                ReviewStoreTerms?.Invoke(terms, token) ?? throw new InvalidOperationException("No review window."), token);
            token.ThrowIfCancellationRequested();
            if (!ready && !SavePreferences(Options with { CheckStore = false }))
                storeSetupIssue = "Store checks skipped. Couldn’t save your choice. Try again in Settings.";
            return ready;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            // An unavailable or unrecognized agreement isn't a refusal.
            // Leave the preference intact and don't send this scan to the Store.
            storeSetupIssue = "Couldn’t verify Microsoft Store terms. Select Check now to retry.";
            return false;
        }
    }
    public DateTimeOffset? LastCheckedAt => snapshot?.CompletedAt;
    public bool ShowingSavedList { get; private set; }
    public string InventorySummary => DescribeScan(includeInventory: true);
    internal string ScanSummary => DescribeScan(includeInventory: false);
    private string DescribeScan(bool includeInventory)
    {
        var updates = UpdateCount; var applications = TotalCount;
        if (LastCheckedAt is not { } date) return "Select Check now to scan installed apps.";
        var checkedAt = date.ToLocalTime().ToString("g");
        if (ShowingSavedList) return $"Saved list  •  {applications} {(applications == 1 ? "application" : "applications")}  •  {checkedAt}";
        var label = updates == AutomaticUpdateCount ? $"{updates} {(updates == 1 ? "update" : "updates")} available"
            : $"{updates} newer {(updates == 1 ? "release" : "releases")}";
        if (ReviewCount > 0) label += $" • {ReviewCount} to check";
        if (includeInventory) return $"{label} • {applications} {(applications == 1 ? "application" : "applications")} • {checkedAt}";
        if (updates == 0 && ReviewCount == 0)
            label = HasUpdateResults ? "No updates found" : "No update results";
        return $"{label}  •  {checkedAt}";
    }
    public bool CanClearSearch => !string.IsNullOrWhiteSpace(SearchText);
    public bool CanRetryScan => initialScanCancelled && !RefreshOperationActive;
    private bool initialScanCancelled;
    public string EmptyMessage => ShowingSavedList && !IsRefreshing && (UpdatesOnly || TotalCount == 0) ? "Select Check now to check the saved apps for updates."
        : !Options.AtStartup && LastCheckedAt is null && !IsRefreshing && RefreshMessage == "Ready" ? "Select Check now to find updates." : initialScanCancelled ? "Scan cancelled" : TotalCount == 0
        ? IsRefreshing ? "Finding installed applications..." : CoverageWarnings.Count > 0 ? "Inventory is unavailable or incomplete. Select Check now to try again." : "No installed applications were found. Select Check now to check again."
        : HiddenMatchCount() is > 0 and var hidden ? $"{hidden} hidden {(hidden == 1 ? "match" : "matches")}. Use the switch below to show {(hidden == 1 ? "it" : "them")}."
        : SourceFilter != UpdateSource.All ? "No matches. Choose All sources or clear your search."
        : CanClearSearch ? UpdatesOnly ? "No updates match your search. Try All apps." : "No apps match your search."
        : UpdatesOnly ? HasUpdateResults ? "No updates found." : "No update results. See scan details."
        : "No applications to show.";
    private int HiddenMatchCount()
    {
        if (!ShowInventoryOptions || ShowAdditionalApps || VisibleApps.Count != 0) return 0;
        var now = clock.GetUtcNow();
        var query = SearchText.Trim();
        return overview.Count(row => MatchesFilters(row, query, now));
    }

    private bool MatchesFilters(AppRow row, string query, DateTimeOffset now)
    {
        if (SourceFilter != UpdateSource.All && SourceOf(row, now) != SourceFilter) return false;
        if (query.Length == 0) return true;
        bool Matches(AppRow item) => new[] { RowPresentation.Title(item, now), item.Installed.Name,
            item.Installed.Publisher, item.Installed.CatalogPackageId, item.Catalog.Latest?.PackageId,
            item.Installed.PackageFamilyName, item.Installed.InstalledVersion, item.FrameworkRelease }
            .Any(value => value?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true);
        return Matches(row) || (UpdatesOnly
            ? row.OfficeProducts.Any(name => name.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            : row.Related.Any(related => Matches(related.Row)));
    }

    public IReadOnlyList<AppRow> VisibleApps
    {
        get
        {
            if(visibleProjection is not null && (!UpdatesOnly || visibleProjection.All(InUpdatesTab)))return visibleProjection;
            var query = SearchText.Trim();
            var now = clock.GetUtcNow();
            var rows = (UpdatesOnly ? snapshot?.Rows.Where(InUpdatesTab) ?? [] : BrowsableApps)
                .Where(row => MatchesFilters(row, query, now)).ToList();
            // Sort on the value the table actually renders. Equal or older
            // observations can have a version in the catalog but a blank cell.
            var labels = new Dictionary<AppRow, (string Text, int Group)>(ReferenceEqualityComparer.Instance);
            foreach (var row in rows)
            {
                var label = sortColumn switch
                {
                    AppSortColumn.Status => StatusLabel(row, now),
                    AppSortColumn.AvailableVersion => RowPresentation.HasVisibleAvailableVersion(row, now)
                        ? RowPresentation.AvailableVersion(row, now) : "",
                    AppSortColumn.InstalledVersion => RowPresentation.InstalledVersion(row),
                    _ => RowPresentation.Title(row, now)
                };
                // A Store confirmation is a populated cell even without a
                // version. Keep it after the numbers and before empty cells.
                int group = sortColumn switch
                {
                    AppSortColumn.AvailableVersion when string.IsNullOrWhiteSpace(label) =>
                        RowPresentation.StoreConfirmationOnly(row, now) ? 1 : 2,
                    AppSortColumn.InstalledVersion when row.Installed.ConflictingVersions || !label.Any(char.IsDigit) => 2,
                    _ => 0
                };
                labels[row] = (label, group);
            }
            rows.Sort((left, right) =>
            {
                var (a, groupA) = labels[left];
                var (b, groupB) = labels[right];
                if (groupA != groupB) return groupA.CompareTo(groupB);
                if (groupA != 0)
                {
                    int names = StringComparer.CurrentCultureIgnoreCase.Compare(left.Installed.Name, right.Installed.Name);
                    return names != 0 ? names : StringComparer.Ordinal.Compare(RowKey(left), RowKey(right));
                }
                var relation = sortColumn is AppSortColumn.InstalledVersion or AppSortColumn.AvailableVersion
                    ? CompareDisplayVersions(a, b) : StringComparer.CurrentCultureIgnoreCase.Compare(a, b);
                // Keep the current runtime ahead of its retained versions in either name order.
                if (relation == 0 && sortColumn == AppSortColumn.Name)
                {
                    var shared = left.SharedRuntimeListedSeparately.CompareTo(right.SharedRuntimeListedSeparately);
                    if (shared != 0) return shared;
                    if (left.SharedRuntimeListedSeparately)
                        return CompareDisplayVersions(RowPresentation.InstalledVersion(right), RowPresentation.InstalledVersion(left));
                }
                if (sortDescending) relation = -relation;
                return relation == 0 ? StringComparer.Ordinal.Compare(RowKey(left), RowKey(right)) : relation;
            });
            return visibleProjection=rows.AsReadOnly();
        }
    }

    private UpdateJournalReadResult? previousAttempts;

    private async Task ReadAttemptsAsync(CancellationToken token)
    {
        if (attempts is null) return;
        try { previousAttempts = await attempts.ReadAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { previousAttempts = new(UpdateJournalState.Unavailable, [], "Update history unavailable."); }
    }

    private AppRow[] PrepareDisplayRows(IReadOnlyList<AppRow> source, DateTimeOffset now)
    {
        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        var rows = source.Select(ProtectCompletedRow).Select(ProtectActivatedRow)
            .Select(row => row with { FollowUp = InstallFollowUp.For(row, previousAttempts, now, uptime),
                SharedRuntimeReason = null, FrameworkRelease = null, SharedOfficeUpdate = false, OfficeProducts = [], InstallationLabel = null, Related = [], Catalog = row.Catalog with {
                Link = OfficialPagePolicy.Sanitize(row), ProductPage = ProductPagePolicy.Sanitize(row,now),
                Latest = row.Catalog.Latest is { } latest ? latest with { InstallerUri = null } : null } }).ToArray();
        var runtimes = rows.Where(row => row.Status == AppStatus.UpdateAvailable && row.Catalog.Latest is { } release
            && VCRuntimeServicingPolicy.ArchitectureFor(release.SourceId, release.PackageId) is not null
            && row.Catalog.Relation == VersionRelation.Greater && row.Catalog.CandidatesComparable
            && !row.IsStale && !AppStatusEvaluator.IsStale(row.Catalog, now) && !row.Catalog.IdentityConflict
            && row.Catalog.VendorTarget is null && RowPresentation.HasNewerObservation(row, now)
            && Upracadabra.Core.Store.StorePreferencePolicy.GetOpinion(row, now) == Upracadabra.Core.Store.StoreCheckOutcome.Unknown
            && (RowPresentation.CanReviewHere(row, now) || RowPresentation.HasPageAction(row, now))).ToArray();
        foreach (var legacy in runtimes.Where(row => row.Catalog.Servicing is not null))
        {
            if (runtimes.Count(active => VCRuntimeServicingPolicy.SameUpdate(legacy, active, now)) == 1)
                rows[Array.IndexOf(rows, legacy)] = legacy with {
                    SharedRuntimeReason = "This older entry shares the runtime listed in Updates. It needs no separate download." };
        }
        WindowsAppRuntimeReleases.DescribeInstalled(rows, now);
        GroupFrameworkOffers(rows, now);
        GroupOfficeOffers(rows, now);
        return rows;
    }

    public void SetSnapshot(AppSnapshot value)
    {
        var now = clock.GetUtcNow();
        var rows = PrepareDisplayRows(value.Rows, now);
        var links = ShowingSavedList ? value.SavedGroups : value.InventoryLinks;
        overview = ProjectInventory(rows, DisplayGroups(rows, links, now, ShowingSavedList));
        snapshot = value with { Rows = rows };
        primaryApps = overview.Where(row => IsPrimaryApp(row, now)).ToArray();
        omitted.IntersectWith(rows.Select(RowKey));
        visibleProjection = null;
        plan = null;
        rowsByKey = rows.GroupBy(RowKey, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        storeWarning = RefreshCoordinator.StoreWarning(rows);
        CoverageSummary = DescribeCoverage();
        Changed(nameof(AllAppsCount));
        Changed(nameof(ReviewCount));
        Changed(nameof(UpdatesListCount));
        Changed(nameof(ShowInventoryOptions));
        Changed(nameof(UpdatesBadge));
        Changed(nameof(AllAppsCaption));
        Changed(nameof(ShowingSavedList));
        Changed(nameof(AppsTabName));
        Changed(nameof(UpdatesTabName));
        if (SelectedKey is not null && !(AllApps ? BrowsableApps : overview).Any(x => RowKey(x) == SelectedKey)) SelectedKey = null;
        foreach (var property in new[] { nameof(VisibleApps), nameof(SelectedRow), nameof(HasVisibleSelection), nameof(DetectedUpdates), nameof(AutomaticUpdateQueue), nameof(AutomaticUpdateCount), nameof(CanStartBatch), nameof(UnresolvedCount), nameof(UpdateCount), nameof(TotalCount), nameof(InventorySummary), nameof(CoverageWarnings), nameof(LastCheckedAt), nameof(EmptyMessage) }) Changed(property);
    }

    private static IEnumerable<(int Owner, int Member, bool OtherVersion)> DisplayGroups(
        AppRow[] rows, IReadOnlyList<InventoryLink> links, DateTimeOffset now, bool saved)
    {
        if (links.Count == 0) yield break;
        var indices = Enumerable.Range(0, rows.Length).GroupBy(i => RowKey(rows[i]))
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
        var parents = links.Select(x => x.OwnerKey).ToHashSet();
        foreach (var link in links.GroupBy(x => x.MemberKey).Where(g => g.Count() == 1).Select(g => g.Single()))
        {
            if (!indices.TryGetValue(link.OwnerKey, out var owner) || !indices.TryGetValue(link.MemberKey, out var member)
                || parents.Contains(link.MemberKey) || rows[owner].IsStale != saved || rows[owner].Catalog.IdentityConflict) continue;
            var row = rows[member];
            // A family lookup cannot disprove an offer. Leave any action, failed
            // comparison or conflicting identity attached to its own top-level row.
            if (row.IsStale != saved || row.Status is AppStatus.UpdateAvailable or AppStatus.Ambiguous or AppStatus.CheckFailed
                || row.Catalog.IdentityConflict || row.Catalog.Relation == VersionRelation.Greater
                || row.Catalog.DisplayLatest?.Relation == VersionRelation.Greater || row.Catalog.VendorTarget is not null
                || row.Catalog.Store?.Outcome is StoreCheckOutcome.UpdateAvailable or StoreCheckOutcome.Failed
                || row.Catalog.Observations.Any(x => x.Relation == VersionRelation.Greater)
                || RowPresentation.HasPageAction(row, now) || RowPresentation.CanReviewHere(row, now)) continue;
            yield return (owner, member, link.OtherVersion);
        }
    }

    private static AppRow[] ProjectInventory(AppRow[] rows, IEnumerable<(int Owner, int Member, bool OtherVersion)> groups)
    {
        var grouped = new Dictionary<int,List<RelatedRegistration>>();
        var nested = new HashSet<int>();
        foreach (var (owner, member, otherVersion) in groups)
        {
            if (!grouped.TryGetValue(owner, out var related)) grouped[owner] = related = [];
            related.Add(new(rows[member], otherVersion));
            nested.Add(member);
        }
        if (nested.Count == 0) { RowPresentation.LabelCopies(rows); return rows; }
        foreach (var (index, related) in grouped)
            rows[index] = rows[index] with { Related = related.OrderBy(x => x.Row.Installed.Name, StringComparer.CurrentCultureIgnoreCase).ToArray() };
        var visible = Enumerable.Range(0, rows.Length).Where(i => !nested.Contains(i)).ToArray();
        var result = visible.Select(i => rows[i]).ToArray();
        RowPresentation.LabelCopies(result);
        for (var i = 0; i < visible.Length; i++) rows[visible[i]] = result[i];
        return result;
    }

    private static void GroupOfficeOffers(AppRow[] rows, DateTimeOffset now)
    {
        // One Click-to-Run configuration services the suite. Keep every registration
        // and every distinct installation route. Group only the exact same guide.
        var offers = Enumerable.Range(0, rows.Length)
            .Where(i => rows[i] is { IsStale: false, Status: AppStatus.UpdateAvailable,
                Catalog: { NativeBinding: null, IdentityConflict: false, DisplayLatest.Binding: {
                    ProviderId: WindowsPublisherReleases.Id, PackageId: WindowsPublisherReleases.Office } } }
                && RowPresentation.GetPageUri(rows[i], now) == WindowsPublisherReleases.OfficeGuide
                && !RowPresentation.CanReviewHere(rows[i], now))
            .GroupBy(i => (rows[i].Installed.Scope, rows[i].Installed.InstalledVersion,
                rows[i].Catalog.DisplayLatest!.Version, rows[i].Catalog.DisplayLatest!.Binding.ReleaseChannel));
        foreach (var group in offers)
        {
            int[] members = group.OrderBy(i => rows[i].Installed.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            if (members.Length < 2) continue;
            var products = members.Select(i => rows[i].Installed.Name).ToArray();
            foreach (int i in members)
                rows[i] = rows[i] with { SharedOfficeUpdate = i != members[0], OfficeProducts = products };
        }
    }

    private static void GroupFrameworkOffers(AppRow[] rows, DateTimeOffset now)
    {
        var groups = from index in Enumerable.Range(0, rows.Length)
                     let row = rows[index]
                     let framework = WindowsAppRuntimeVersionPolicy.SharedFramework(row, now)
                     where framework.HasValue && StorePreferencePolicy.GetOpinion(row, now) == StoreCheckOutcome.Unknown
                        && !RowPresentation.CanReviewHere(row, now)
                        && row.Status is AppStatus.UpdateAvailable or AppStatus.NoNewerCatalogVersion or AppStatus.InstalledNewer
                     group (Index: index, Row: row, Version: framework.Value.Installed)
                        by (framework.Value.Architecture, row.Installed.Scope, row.Catalog.Latest!.Version);
        foreach (var group in groups)
        {
            var newest = group.MaxBy(item => item.Version);
            var needsUpdate = newest.Row.Status == AppStatus.UpdateAvailable;
            var page = needsUpdate ? RowPresentation.GetPageUri(newest.Row, now) : null;
            foreach (var entry in group)
            {
                if (entry.Version >= newest.Version) continue;
                // Never discard a distinct route or transfer one registration's authority to another.
                if (needsUpdate && RowPresentation.GetPageUri(entry.Row, now) != page) continue;
                rows[entry.Index] = entry.Row with {
                    SharedRuntimeReason = $"Version {newest.Version} is installed. Windows keeps older versions for apps that use them." };
            }
        }
    }

    // Local ageing only: no timer or activation path calls an inventory, catalog or updater.
    public void ReevaluateFreshness()
    {
        // Saved entries were all marked stale on load. Re-evaluating stripped
        // observations can only replace the visible rows, never verify them.
        if (snapshot is null || ShowingSavedList) return;
        var now = clock.GetUtcNow();
        if (IsRefreshing) return;
        var rows = snapshot.Rows.Select(row =>
        {
            // A rejected registration needs new evidence. Ageing the previous
            // catalog or Store result cannot establish the installed version.
            if (row is { IsStale:true, Status:AppStatus.NotChecked }) return row;
            if (row.OwnRelease is { } own)
                return own.IsFresh(now) ? row : row with { IsStale = true, Status = AppStatus.NotChecked };
            if (row.Catalog.Store is not null || row.Catalog.RuntimeDownload is not null)
            {
                var evaluated = AppStatusEvaluator.Evaluate(row.Installed, row.Catalog, now);
                return evaluated with { IsStale = row.IsStale || evaluated.IsStale };
            }
            if (row.Catalog.Observations.Count == 0)
                return row.IsStale || !AppStatusEvaluator.IsStale(row.Catalog, now) ? row : row with { IsStale = true };
            var catalog = row.Catalog.DisplayLatest is { } display && (!display.Binding.Binds(row.Installed) || !display.IsFresh(now))
                ? row.Catalog with { DisplayLatest = null } : row.Catalog;
            return AppStatusEvaluator.Evaluate(row.Installed, catalog, now) with {
                IsStale = row.IsStale || !catalog.Observations.Any(x => x.Binding.Binds(row.Installed) && x.IsFresh(now)) };
        }).ToList();
        if (rows.Where((row, index) => row.Status != snapshot.Rows[index].Status || row.IsStale != snapshot.Rows[index].IsStale
            || row.Catalog.DisplayLatest != snapshot.Rows[index].Catalog.DisplayLatest).Any())
            SetSnapshot(snapshot with { Rows = rows });
        else
        {
            var coverage = DescribeCoverage();
            if (coverage == CoverageSummary) return;
            CoverageSummary = coverage;
            Changed(nameof(CoverageSummary));
        }
    }

    public bool CanOpenCreativeCloud(AppRow displayed)
    {
        ReevaluateFreshness();
        return AreUpdateActionsEnabled && rowsByKey.TryGetValue(RowKey(displayed), out var current)
            && current.Installed == displayed.Installed && RowPresentation.UsesCreativeCloud(current, clock.GetUtcNow());
    }

    public bool CanOpenStoreOffer(AppRow displayed)
    {
        ReevaluateFreshness();
        return AreUpdateActionsEnabled && rowsByKey.TryGetValue(RowKey(displayed), out var current)
            && current.Installed == displayed.Installed && current.Catalog.Store == displayed.Catalog.Store
            && RowPresentation.OpensStore(current, clock.GetUtcNow());
    }

    public bool TryGetDownloadUri(string rowKey, out Uri? uri)
    {
        ReevaluateFreshness();
        uri=null;if(!AreUpdateActionsEnabled)return false;
        var row = snapshot?.Rows.FirstOrDefault(item => RowKey(item) == rowKey);
        uri = row is null ? null : RowPresentation.GetPageUri(row, clock.GetUtcNow());
        return uri is not null;
    }
    internal bool CanUseDetailsAction(AppRow displayed, AppDetailsAction action)
    {
        // A manual scan consumes no destination or install authority from the
        // old result. Repeat the current, visible request without ageing it first.
        if (action.Route == DetailRoute.Scan)
            return AreUpdateActionsEnabled && !RefreshOperationActive &&
                VisibleApps.Any(row => ReferenceEquals(displayed, row)) &&
                AppDetailsAction.For(displayed, clock.GetUtcNow()) == action;
        ReevaluateFreshness();
        if (!AreUpdateActionsEnabled || action.Route == DetailRoute.None || snapshot is null ||
            !rowsByKey.TryGetValue(RowKey(displayed), out var row) || !ReferenceEquals(displayed, row) ||
            snapshot.Rows.Count(candidate => RowKey(candidate) == RowKey(row)) != 1 ||
            AppDetailsAction.For(row, clock.GetUtcNow()) != action) return false;
        return action.Route switch
        {
            DetailRoute.SelfUpdate => CanReviewOwnUpdate(row),
            DetailRoute.Review => CanApplyUpdate(row),
            DetailRoute.PublisherSetup => !ShowingSavedList && !RefreshOperationActive &&
                VisibleApps.Any(candidate => ReferenceEquals(candidate, row)) && RowPresentation.CanReviewPublisher(row, clock.GetUtcNow()),
            DetailRoute.Store => CanOpenStoreOffer(row),
            DetailRoute.CreativeCloud => CanOpenCreativeCloud(row),
            DetailRoute.OpenApp => !ShowingSavedList && !RefreshOperationActive &&
                VisibleApps.Any(candidate => ReferenceEquals(candidate, row)) &&
                RowPresentation.LocalClient(row, clock.GetUtcNow()) is not null,
            DetailRoute.Page => action.Page is not null && TryGetDownloadUri(RowKey(row), out var page)
                && page == action.Page && OfficialPagePolicy.IsPageUri(page),
            DetailRoute.WindowsUpdate => true,
            _ => false
        };
    }
    public static string RowKey(AppRow row) => Upracadabra.Core.Inventory.InstalledInstanceKey.For(row.Installed);
    internal bool IsSortedBy(AppSortColumn column, bool descending) => column == sortColumn && descending == sortDescending;
    public void SetSort(AppSortColumn column, bool descending) { sortColumn = column; sortDescending = descending; Changed(nameof(VisibleApps)); }

    private readonly CancellationTokenSource dependencyLifetime=new();
    private bool dependencyChecking,dependencyClosed;
    public bool NativeReadsPaused {get;private set;}
    public event Action<IReadOnlyList<DependencyActivation>>? DependencyActivated;
    private readonly object lifecycleGate=new();
    private Task<DependencyReconciliationState>? dependencyCheckTask;
    public Task<DependencyReconciliationState> CheckDependencyAsync(CancellationToken ct=default)
    {
        TaskCompletionSource<DependencyReconciliationState>? source=null;Task<DependencyReconciliationState> task;
        lock(lifecycleGate)
        {
            if(dependencyCheckTask is not {IsCompleted:false})
            {source=new(TaskCreationOptions.RunContinuationsAsynchronously);dependencyCheckTask=source.Task;}
            task=dependencyCheckTask;
        }
        if(source is not null)_=CompleteDependencyCheckAsync(source);
        return ct.CanBeCanceled?task.WaitAsync(ct):task;
    }
    private async Task CompleteDependencyCheckAsync(TaskCompletionSource<DependencyReconciliationState> source)
    {
        try{source.TrySetResult(await CheckDependencyCoreAsync());}
        catch(OperationCanceledException error){source.TrySetCanceled(error.CancellationToken);}
        catch(Exception error){source.TrySetException(error);}
    }
    private async Task<DependencyReconciliationState> CheckDependencyCoreAsync()
    {

        if(dependency is null||dependencyClosed||IsUpdatingApp)return new(NativeReadsPaused,RefreshMessage,[]);
        dependencyChecking=true;UpdateActionStateChanged();
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(dependencyLifetime.Token);
        try
        {
            var state=await dependency.CheckAsync(linked.Token);linked.Token.ThrowIfCancellationRequested();
            if(dependencyClosed)return new(NativeReadsPaused,RefreshMessage,[]);
            if (NativeReadsPaused != state.NativeReadsPaused)
            {
                NativeReadsPaused = state.NativeReadsPaused;
                Changed(nameof(VisibleApps));
            }
            if(state.NativeReadsPaused||state.Activated.Count>0){RefreshMessage=state.Message;Changed(nameof(RefreshMessage));Changed(nameof(CoverageWarnings));}
            Changed(nameof(NativeReadsPaused));UpdateActionStateChanged();
            if(state.Activated.Count>0){InvalidateActivatedRows(state.Activated);DependencyActivated?.Invoke(state.Activated);}
            return state;
        }
        finally{dependencyChecking=false;if(!dependencyClosed){UpdateActionStateChanged();QueueActivationRefresh();}}
    }
    public void StopDependencyChecks(){dependencyClosed=true;activationRefreshQueued=false;dependencyLifetime.Cancel();refreshGeneration++;CancelRefresh();}

    // Activation proves one OS registration, not a whole inventory snapshot. Suppress the
    // old exact row immediately, then coalesce one ordinary inventory/catalog refresh.
    private readonly Dictionary<string,(string Fingerprint,string OsVersion)> activatedRows=new(StringComparer.Ordinal);
    private string? activationRefreshIssue;
    private bool activationRefreshQueued,activationRefreshRunning,activationAutoRefreshSuppressed;
    private IDisposable? activationOperation;
    internal Task ActivationRefreshTask {get;private set;}=Task.CompletedTask;
    private AppRow ProtectActivatedRow(AppRow row)=>activatedRows.TryGetValue(RowKey(row),out var activation)
        && NumericReleaseVersion.Compare(row.Installed.InstalledVersion,activation.OsVersion) is not (VersionRelation.Equal or VersionRelation.Greater)
        ?row with{IsStale=true,Status=AppStatus.NotChecked}:row;
    private void InvalidateActivatedRows(IReadOnlyList<DependencyActivation> activations)
    {
        if(snapshot is null)return;var changed=false;
        foreach(var activation in activations)
        foreach(var row in snapshot.Rows)
        {
            var key=RowKey(row);
            if(activatedRows.ContainsKey(key)||UpdatePlanningRequest.Fingerprint(row.Installed)!=activation.SnapshotFingerprint
                ||UpdaterDependencyPolicy.Bind(row.Installed,row.Catalog.Latest?.SourceId,row.Catalog.Latest?.PackageId,activation.PackageVersion) is not {} target
                ||target.Version!=activation.OsVersion||row.Catalog.Latest?.Version!=activation.PackageVersion)continue;
            activatedRows[key]=(activation.SnapshotFingerprint,activation.OsVersion);changed=true;
        }
        if(!changed)return;
        if(!activationAutoRefreshSuppressed&&!IsUpdatingApp&&!ownUpdateBusy&&!HasUpdateCommand)activationOperation??=BeginRefreshOperation();
        activationRefreshQueued=true;activationRefreshIssue=null;
        SetSnapshot(snapshot);
    }
    private bool CanRefreshActivation=>!activationAutoRefreshSuppressed&&!dependencyClosed&&!dependencyChecking&&!NativeReadsPaused&&!IsUpdatingApp&&!ownUpdateBusy&&!HasUpdateCommand;
    private void QueueActivationRefresh()
    {
        if(!activationRefreshQueued||activationRefreshRunning||!CanRefreshActivation)return;
        activationRefreshRunning=true;ActivationRefreshTask=RefreshAfterActivationAsync();
    }
    private async Task RefreshAfterActivationAsync()
    {
        try
        {
            await Task.Yield();
            if(refreshTask is {IsCompleted:false} preceding)await preceding;
            if(activationRefreshQueued&&CanRefreshActivation)await RefreshAsync();
        }
        finally{activationRefreshRunning=false;activationOperation?.Dispose();activationOperation=null;}
    }
    private AppSnapshot RetainActivationInformation(AppSnapshot fresh,AppSnapshot? previous)
    {
        if(activatedRows.Count==0)return fresh;
        if(!fresh.Complete&&previous is not null)
            fresh=fresh with{Rows=fresh.Rows.Concat(previous.Rows.Where(old=>!fresh.Rows.Any(row=>RowKey(row)==RowKey(old)))
                .Select(old=>old with{IsStale=true,Status=AppStatus.NotChecked})).ToArray()};
        foreach(var entry in activatedRows.ToArray())
        {
            var current=fresh.Rows.SingleOrDefault(row=>RowKey(row)==entry.Key);
            if(current is null&&fresh.Complete||current is not null&&NumericReleaseVersion.Compare(current.Installed.InstalledVersion,entry.Value.OsVersion) is VersionRelation.Equal or VersionRelation.Greater)
                activatedRows.Remove(entry.Key);
        }
        activationRefreshIssue=activatedRows.Count==0?null:"App Installer registration succeeded. Select Check now to confirm the active version.";
        return fresh;
    }

    public async Task InitializeAsync()
    {
        // A local check for a pending App Installer activation can still run.
        // Only an explicit scan may resume catalog requests in a saved session.
        if (!Options.AtStartup) activationAutoRefreshSuppressed = true;
        if (cache is not null)
        {
            if (await cache.LoadAsync(CancellationToken.None) is { } saved)
            {
                await ReadAttemptsAsync(CancellationToken.None);
                coordinator.RestoreSnapshot(saved);
                ShowingSavedList = true;
                SetSnapshot(saved);
            }
            cacheRecoveryIssue = cache.LastLoadIssue; Changed(nameof(CoverageWarnings));
        }
        if (Options.AtStartup) await RefreshAsync();
        else if (snapshot is not null) { AllApps = true; RefreshMessage = "Showing saved inventory"; }
    }

    // Only the window's startup path calls this. A later Check now, a saved
    // snapshot or an empty filtered view must never move the user's tab.
    internal bool OpenStartupInventory()
    {
        if (!Options.AtStartup || ShowingSavedList || !UpdatesOnly || RefreshOperationActive
            || !AreUpdateActionsEnabled || CanClearSearch || SourceFilter != UpdateSource.All
            || LastTimings is not { Installations: > 0 } || TotalCount == 0 || UpdatesListCount != 0
            || snapshot is null || snapshot.Rows.All(row => row.IsStale)) return false;
        AllApps = true;
        return true;
    }

    private readonly Dictionary<string,AppRow> completedRows=new(StringComparer.Ordinal);
    private Task? completionRefreshTask;
    private bool completionRefreshRequested,completionRefreshCancelled,completionRefreshRunning;
    private IDisposable? completionOperation;
    private string? completionRefreshIssue;
    public bool IsCompletionPending(AppRow row)=>completedRows.ContainsKey(RowKey(row));
    private AppRow ProtectCompletedRow(AppRow row)=>IsCompletionPending(row)?row with{IsStale=true,Status=AppStatus.NotChecked}:row;
    private DateTimeOffset? lastInstallerCompletion;

    // A subsequent scan may confirm a late registration for the results panel.
    // This never rewrites the operation receipt or clears a held journal entry.
    internal string? ConfirmedAfterCheck(BatchItemOutcome item)
    {
        if (lastInstallerCompletion is not { } ended || snapshot is not { } fresh || fresh.StartedAt < ended
            || item.NativeResult is not { VerifiedUpdated: false, CompletionEvidence: UpdateCompletionEvidence.NativeOperationCompleted,
                Status: "NotUpdated" or "VerificationFailed" }
            || item.ConfirmedRow is not { } approved || approved.Catalog.VendorTarget is not null
            || approved.Catalog.Latest?.SourceId != ManifestResolver.PublicSourceId
            || approved.Installed.Identity != item.Row.Installed.Identity) return null;
        var key = RowKey(item.Row);
        var matches = fresh.Rows.Where(row => RowKey(row) == key).Take(2).ToArray();
        return matches is [var current] && CompletedInstallation.Confirmed(current, approved, fresh.StartedAt, clock.GetUtcNow())
            ? current.Installed.InstalledVersion : null;
    }

    internal static bool RegistrationRejected(BatchItemOutcome item) => item is
    {
        Disposition: BatchItemDisposition.Blocked,
        NativeResult: null,
        PreparationFailure: { Origin: UpdateErrorOrigin.ManagedPolicy,
            Stage: AppUpdatePreparationStage.InstalledIdentity or AppUpdatePreparationStage.LocalInstallation }
    };

    private void RetireUnconfirmedOffers(BatchUpdateResult result)
    {
        // The original copy is no longer confirmed. An in-use interpreter
        // can be retried after closing it, without rejecting the offer.
        // Keep the registration, never claim an install, and invalidate only the
        // specific observation that was checked. A new scan restores eligibility.
        if (snapshot is not { } current || ShowingSavedList || IsRefreshing) return;
        AppRow[]? changed = null;
        static bool PythonChanged(BatchItemOutcome item) =>
            item.Row.Catalog.PythonSetup is not null && item is
                { Disposition: BatchItemDisposition.PendingRegistration } or
                { NativeResult: { Status: PythonSetupPolicy.Changed, CompletionEvidence: UpdateCompletionEvidence.NoMutation } };
        static bool SetupNeedsCheck(BatchItemOutcome item) =>
            item.Row.Catalog.DisplayLatest?.LocalSetupVerified == true && item.NativeResult is
                { Status: "PublisherChanged" or "PublisherHandoff" or "PublisherError" or "PublisherRestart" } or
                { Status: "Cancelled", InstallerCode: 1223 or 1602 };
        foreach (var blocked in result.Items.Where(item => RegistrationRejected(item) || PythonChanged(item) || SetupNeedsCheck(item)))
        {
            var original = blocked.Row;
            var matches = current.Rows.Select((row,index) => (row,index))
                .Where(entry => RowKey(entry.row) == RowKey(original)).Take(2).ToArray();
            if (matches is not [(var row,var index)] || row.IsStale || row.Installed != original.Installed
                || row.Catalog.CheckedAt != original.Catalog.CheckedAt || row.Catalog.Latest != original.Catalog.Latest
                || row.Catalog.PythonSetup != original.Catalog.PythonSetup
                || row.Catalog.DisplayLatest != original.Catalog.DisplayLatest) continue;
            changed ??= current.Rows.ToArray();
            changed[index] = row with { IsStale = true, Status = AppStatus.NotChecked };
        }
        if (changed is not null) SetSnapshot(current with { Rows = changed });
    }

    public Task RefreshAfterCompletedUpdatesAsync(BatchUpdateResult result, Action? beforeScan = null)
    {
        if(dependencyClosed)return Task.CompletedTask;
        RetireUnconfirmedOffers(result);
        var ended=result.Items.Where(x=>x.NativeResult?.CompletionEvidence==UpdateCompletionEvidence.NativeOperationCompleted&&x.Disposition!=BatchItemDisposition.PendingRegistration).ToArray();
        if(ended.Length==0)return Task.CompletedTask;
        lastInstallerCompletion = clock.GetUtcNow();
        // The native check has already run under the original operation's guard.
        // Updating the display must not start a second scan of every source.
        if (snapshot is { } scan && !RefreshOperationActive && !IsRefreshing && !NativeReadsPaused
            && !completionRefreshRunning && !IsUpdatingApp && !ownUpdateBusy && !HasUpdateCommand)
        {
            var rows = scan.Rows.ToArray();
            var remaining = new List<BatchItemOutcome>();
            foreach (var group in ended.GroupBy(item => RowKey(item.Row)))
            {
                var indices = Enumerable.Range(0, rows.Length).Where(i => RowKey(rows[i]) == group.Key).Take(2).ToArray();
                if (indices.Length == 1 && group.Count() == 1 && !completedRows.ContainsKey(group.Key)
                    && CompletedInstallation.Project(group.Single(), rows[indices[0]]) is { } replacement
                    && CompletedInstallation.CanReplace(rows, indices[0], replacement))
                    rows[indices[0]] = replacement;
                else remaining.AddRange(group);
            }
            if (remaining.Count < ended.Length)
            {
                var updated = scan with { Rows = rows };
                SetSnapshot(updated);
                if (remaining.Count == 0) return SaveInstallationResultsAsync(updated);
                ended = remaining.ToArray();
            }
        }
        beforeScan?.Invoke();
        foreach(var item in ended.Where(x=>x.NativeResult!.VerifiedUpdated))completedRows[RowKey(item.Row)]=item.ConfirmedRow??item.Row;
        completionRefreshRequested=true;completionRefreshCancelled=false;
        if(!IsUpdatingApp&&!ownUpdateBusy&&!HasUpdateCommand)completionOperation??=BeginRefreshOperation();
        if(completedRows.Count>0){completionRefreshIssue=null;if(snapshot is not null)SetSnapshot(snapshot);}
        if(completionRefreshTask is {IsCompleted:false})return completionRefreshTask;
        completionRefreshRunning=true;UpdateActionStateChanged();
        return completionRefreshTask=ReconcileCompletedUpdatesAsync();
    }
    private Task SaveInventoryAsync(AppSnapshot value)
    {
        if (cache is null) return Task.CompletedTask;
        if (value.InventoryLinks.Count == 0) return cache.SaveAsync(value, CancellationToken.None);
        var now = clock.GetUtcNow();
        var groups = DisplayGroups(PrepareDisplayRows(value.Rows, now), value.InventoryLinks, now, saved:false);
        return cache.SaveAsync(value, CancellationToken.None, groups.ToArray());
    }
    private async Task SaveInstallationResultsAsync(AppSnapshot updated)
    {
        if (cache is null) return;
        try
        {
            await SaveInventoryAsync(updated);
            if (cacheRecoveryIssue is not null)
            {
                cacheRecoveryIssue = null;
                Changed(nameof(CoverageWarnings));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            cacheRecoveryIssue = "Results could not be saved. Select Check now to try again.";
            Changed(nameof(CoverageWarnings));
        }
    }

    private async Task ReconcileCompletedUpdatesAsync()
    {
        await Task.Yield();var deadline=clock.GetUtcNow()+TimeSpan.FromSeconds(30);var attempts=0;var waits=0;
        try
        {
            while(!dependencyClosed&&!completionRefreshCancelled&&completionRefreshRequested&&attempts<3&&waits<30&&clock.GetUtcNow()<deadline)
            {
                dependencyLifetime.Token.ThrowIfCancellationRequested();
                if(IsUpdatingApp||ownUpdateBusy||HasUpdateCommand)
                {waits++;await Delay(dependencyLifetime.Token);continue;}
                completionOperation??=BeginRefreshOperation();
                var token=refreshCancellation!.Token;token.ThrowIfCancellationRequested();
                if(refreshTask is {IsCompleted:false} preceding)await preceding.WaitAsync(TimeSpan.FromSeconds(30),clock,token);
                token.ThrowIfCancellationRequested();
                attempts++;await RefreshAttemptAsync(joinCompletion:false).WaitAsync(TimeSpan.FromSeconds(30),clock,token);
                token.ThrowIfCancellationRequested();
                // Registration has its own reconciliation owner; do not scan or spin over it.
                if(NativeReadsPaused){attempts--;waits++;SetRefreshPhase("Waiting for App Installer registration...");await Delay(token);continue;}
                completionRefreshRequested=completedRows.Count>0;
                if(completionRefreshRequested&&attempts<3)
                {SetRefreshPhase("Checking updated installations...");await Delay(token);}
            }
        }
        catch(OperationCanceledException){if(!dependencyClosed){RefreshMessage=RefreshCancelledMessage;Changed(nameof(RefreshMessage));}}
        catch(TimeoutException){CancelRefresh();if(refreshTask is {IsCompleted:false} pending)try{await pending;}catch(OperationCanceledException){}}
        catch(Exception){/* No retry can execute an updater. */}
        finally
        {
            completionRefreshRequested=false;completionRefreshRunning=false;
            if(!dependencyClosed&&completedRows.Count>0){completionRefreshIssue="The update finished, but we could not confirm the installed version. Select Check now to try again.";Changed(nameof(CoverageWarnings));}
            completionOperation?.Dispose();completionOperation=null;
            if(!dependencyClosed)UpdateActionStateChanged();
        }
        Task Delay(CancellationToken token)=>reconciliationDelay?.Invoke(TimeSpan.FromSeconds(1),token)??Task.Delay(TimeSpan.FromSeconds(1),clock,token);
    }
    private AppSnapshot RetainCompletionInformation(AppSnapshot fresh,AppSnapshot? previous)
    {
        if(completedRows.Count==0)return fresh;
        if(!fresh.Complete&&previous is not null)fresh=fresh with{Rows=fresh.Rows.Concat(previous.Rows.Where(old=>!fresh.Rows.Any(row=>RowKey(row)==RowKey(old))).Select(old=>old with{IsStale=true,Status=AppStatus.NotChecked})).ToArray()};
        foreach(var entry in completedRows.ToArray())
        {
            var current=fresh.Rows.SingleOrDefault(row=>RowKey(row)==entry.Key);
            if(current is null)continue;
            var approved=entry.Value;
            if (CompletedInstallation.Confirmed(current, approved, fresh.StartedAt, clock.GetUtcNow()))
                completedRows.Remove(entry.Key);
        }
        if(completedRows.Count==0)completionRefreshIssue=null;
        return fresh;
    }
    private Task? refreshTask;
    public Task RefreshAsync()=>RefreshAttemptAsync(joinCompletion:true);
    private Task RefreshAttemptAsync(bool joinCompletion)
    {
        TaskCompletionSource source;
        lock(lifecycleGate)
        {
            // Public callers join the entire completion session; its own retries must not await themselves.
            if(joinCompletion&&completionRefreshTask is {IsCompleted:false})return completionRefreshTask;
            if(refreshTask is {IsCompleted:false})return refreshTask;
            activationAutoRefreshSuppressed=false;source=new(TaskCreationOptions.RunContinuationsAsynchronously);refreshTask=source.Task;
        }
        // Publish before invoking code that can raise an activation event and reenter.
        _=CompleteRefreshAsync(source);return source.Task;
    }
    private async Task CompleteRefreshAsync(TaskCompletionSource source)
    {
        try{await RefreshCoreAsync();source.TrySetResult();}
        catch(OperationCanceledException error){source.TrySetCanceled(error.CancellationToken);}
        catch(Exception error){source.TrySetException(error);}
    }
    // A narrow reference-counted lifetime covers preflight and automatic retry gaps.
    // Each waiter cancels its own operation, never shared dependency reconciliation.
    private int refreshOperationDepth;
    private bool refreshPublishing;
    public bool RefreshOperationActive=>refreshOperationDepth>0;
    public bool CanCancelRefresh=>RefreshOperationActive&&!refreshPublishing&&refreshCancellation?.IsCancellationRequested==false;
    public string RefreshPhaseMessage {get;private set;}="";
    private IDisposable BeginRefreshOperation()
    {
        if(refreshOperationDepth++==0)
        {
            refreshCancellation=new();refreshPublishing=false;
            SetRefreshCancelledNotice(false);
            RefreshPhaseMessage=dependency is null?"Reading installed applications...":"Checking App Installer status...";
            Changed(nameof(RefreshOperationActive));Changed(nameof(RefreshPhaseMessage));Changed(nameof(CanCancelRefresh));UpdateActionStateChanged();
        }
        return new RefreshOperationLease(this);
    }
    private sealed class RefreshOperationLease(MainWindowViewModel owner):IDisposable
    {
        private MainWindowViewModel? current=owner;
        public void Dispose()
        {
            var target=Interlocked.Exchange(ref current,null);if(target is null||--target.refreshOperationDepth!=0)return;
            target.refreshCancellation?.Dispose();target.refreshCancellation=null;target.refreshPublishing=false;
            if(target.dependencyClosed)return;
            target.SetRefreshCancelledNotice(target.snapshot is not null && target.RefreshMessage == RefreshCancelledMessage);
            target.Changed(nameof(RefreshOperationActive));target.Changed(nameof(CanRetryScan));target.Changed(nameof(CanCancelRefresh));target.UpdateActionStateChanged();
        }
    }
    private void SetRefreshPhase(string phase)
    {
        if(refreshCancellation?.IsCancellationRequested==true)phase="Cancelling refresh...";
        if(RefreshPhaseMessage==phase)return;RefreshPhaseMessage=phase;Changed(nameof(RefreshPhaseMessage));
    }
    // File/signature checks are limited to manual update candidates on a worker
    // thread. Never probe from a WPF binding, saved inventory or test replay.
    internal static AppSnapshot AttachLocalClients(AppSnapshot scan, DateTimeOffset now,
        Func<Core.Inventory.InstalledApp, bool> verify, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var clients = scan.Rows.GroupBy(row => Platform.Windows.AppUpdates.InstalledAppLauncher.Identify(row.Installed));
        var verified = new HashSet<AppRow>(ReferenceEqualityComparer.Instance);
        foreach (var group in clients)
        {
            token.ThrowIfCancellationRequested();
            if (group.Key is null || group.Count() != 1) continue;
            var row = group.First();
            if (RowPresentation.LocalClientCandidate(row, now) == group.Key && verify(row.Installed))
                verified.Add(row);
        }
        token.ThrowIfCancellationRequested();
        if (verified.Count == 0 && scan.Rows.All(row => !row.Catalog.LocalAppVerified)) return scan;
        return scan with { Rows = scan.Rows.Select(row =>
        {
            var ready = verified.Contains(row);
            return ready == row.Catalog.LocalAppVerified ? row :
                row with { Catalog = row.Catalog with { LocalAppVerified = ready } };
        }).ToArray() };
    }

    private async Task RefreshCoreAsync()
    {
        if(IsRefreshing||IsUpdatingApp||ownUpdateBusy||HasUpdateCommand||dependencyClosed)return;
        using var operation=BeginRefreshOperation();
        var token=refreshCancellation!.Token;var generation=++refreshGeneration;
        initialScanCancelled=false;Changed(nameof(CanRetryScan));Changed(nameof(EmptyMessage));
        AppSnapshot? completed=null;var previous=snapshot;var terminal="";
        using var releaseLifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<Updates.OwnReleaseScanner.Result?>? ownCheck = null;
        try
        {
            token.ThrowIfCancellationRequested();
            if(dependency is not null)SetRefreshPhase("Checking App Installer status...");
            DependencyReconciliationState state;
            try{state=await CheckDependencyAsync(token);}
            catch(OperationCanceledException){throw;}
            catch(Exception){dependencyRefreshIssue=RefreshMessage="App Installer registration could not be checked. Previous information is retained. Select Check now to try again.";return;}
            token.ThrowIfCancellationRequested();
            dependencyRefreshIssue=null;
            if(state.NativeReadsPaused){RefreshMessage=state.Message;return;}
            if(dependencyClosed||IsUpdatingApp||ownUpdateBusy||HasUpdateCommand)return;
            activationRefreshQueued=false;
            var checkStore = await PrepareStoreAsync(token);
            token.ThrowIfCancellationRequested();
            if (dependencyClosed) return;
            IsRefreshing=true;RefreshMessage="Reading installed applications...";SetRefreshPhase(RefreshMessage);
            // Retain observed facts; the operation lifetime disables actions until publication.
            Changed(nameof(IsRefreshing));UpdateActionStateChanged();Changed(nameof(RefreshMessage));Changed(nameof(EmptyMessage));
            var progress=new Progress<RefreshPhase>(phase=>
            {
                if(!IsRefreshing||generation!=refreshGeneration||token.IsCancellationRequested||refreshPublishing)return;
                RefreshMessage=phase switch{RefreshPhase.Inventory=>"Reading installed applications...",RefreshPhase.CatalogSource=>"Refreshing public catalog metadata...",RefreshPhase.PackagedStore=>"Checking Microsoft Store updates...",RefreshPhase.RecheckingStore=>"Confirming installed Store versions…",RefreshPhase.DesktopStore=>"Checking desktop apps with Microsoft Store...",_=>"Comparing installed and available versions..."};
                SetRefreshPhase(RefreshMessage);Changed(nameof(RefreshMessage));
            });
            // Overlap the desktop release request with inventory and catalog work.
            // Automatic verification retries should not issue repeated GitHub requests.
            if (OwnScanner is not null && !completionRefreshRunning && !UpdateDistribution.IsStore)
                ownCheck = OwnScanner.CheckAsync(clock, releaseLifetime.Token);
            var fresh=await coordinator.PrepareRefreshAsync(token, progress, checkStore);
            var display = fresh;
            if (VerifyClient is { } verify)
            {
                SetRefreshPhase("Checking built-in updaters…");
                display = await Task.Run(() => AttachLocalClients(fresh, clock.GetUtcNow(), verify, token), token);
            }
            if (ownCheck is { IsCompleted: false }) SetRefreshPhase("Checking Upracadabra…");
            var ownResult = ownCheck is not null ? await ownCheck :
                previous?.Rows.FirstOrDefault(r => r.OwnRelease is not null && !r.IsStale) is { OwnRelease: { } earlier } prior
                    && earlier.IsFresh(clock.GetUtcNow()) ? new Updates.OwnReleaseScanner.Result(earlier, prior.Status) : null;
            await ReadAttemptsAsync(token);
            token.ThrowIfCancellationRequested();if(dependencyClosed||generation!=refreshGeneration)return;
            // Saving and publication form the noncancellable commit. Late cancellation cannot
            // claim to roll back cache writes or re-enable a protected completed target.
            refreshPublishing=true;Changed(nameof(CanCancelRefresh));SetRefreshPhase("Updating the application list...");
            coordinator.PublishPreparedSnapshot(fresh);
            fresh=RetainCompletionInformation(RetainActivationInformation(display,previous),previous);
            terminal=fresh.Complete?"Refresh complete":"Refresh complete with coverage limits";
            // Never replace a saved inventory with an empty or entirely retained
            // list after an inventory failure. Store warnings alone are harmless.
            if(cache is not null && (fresh.Complete || coordinator.LastTimings is { Installations: > 0 }))
                try
                {
                    await SaveInventoryAsync(fresh);
                    // Source coverage and the ability to persist the inventory are independent.
                    cacheRecoveryIssue=null;
                }
                catch(Exception error) when(error is IOException or UnauthorizedAccessException){cacheRecoveryIssue="Results could not be saved. Select Check now to try again.";terminal+="; results could not be saved";}
            // No self-update result or installer token is ever loaded from or written to disk.
            completed = OwnScanner?.Attach(fresh, ownResult) ?? fresh;
        }
        catch(OperationCanceledException){initialScanCancelled=previous is null;RefreshMessage=initialScanCancelled?"Scan cancelled":RefreshCancelledMessage;activationRefreshQueued=false;}
        catch(Exception error){RefreshMessage=$"Refresh could not finish (0x{error.HResult:X8}). Previous results retained.";}
        finally
        {
            // A failed inventory provider may exit before the concurrent check.
            // Retire its request before a second scan can use the controller.
            if (ownCheck is not null && completed is null)
            {
                releaseLifetime.Cancel();
                try { await ownCheck; }
                catch (OperationCanceledException) { }
            }
            IsRefreshing=false;
            if(!dependencyClosed&&generation==refreshGeneration)
            {
                if(completed is not null){RefreshMessage=terminal;initialScanCancelled=false;ShowingSavedList=false;SetSnapshot(completed);}
                else if (ownCheck is not null && previous?.Rows.Any(r => r.OwnRelease?.OfferToken is not null) == true)
                    SetSnapshot(previous with { Rows = previous.Rows.Select(r => r.OwnRelease?.OfferToken is null ? r :
                        r with { IsStale = true, Status = AppStatus.NotChecked }).ToArray() });
                if(completed is null && activatedRows.Count>0)activationRefreshIssue="App Installer registration is verified, but the scan didn’t finish. Select Check now to try again.";
                ReevaluateFreshness();Changed(nameof(CanRetryScan));
                Changed(nameof(IsRefreshing));UpdateActionStateChanged();Changed(nameof(RefreshMessage));Changed(nameof(CoverageWarnings));Changed(nameof(EmptyMessage));
            }
            refreshPublishing=false;if(!dependencyClosed)Changed(nameof(CanCancelRefresh));
        }
    }
    public void CancelRefresh()
    {
        if(refreshPublishing)return;
        completionRefreshCancelled=true;activationRefreshQueued=false;activationAutoRefreshSuppressed=true;
        if(refreshCancellation is not {} cancellation||cancellation.IsCancellationRequested)return;
        cancellation.Cancel();SetRefreshPhase("Cancelling refresh...");Changed(nameof(CanCancelRefresh));
    }
    private void Changed([CallerMemberName] string? property = null)
    {
        var rowsChanged = property == nameof(VisibleApps);
        if (rowsChanged || property is nameof(SearchText) or nameof(UpdatesOnly) or nameof(SourceFilter))
        {
            visibleProjection = null;
            plan = null;
        }
        PropertyChanged?.Invoke(this, new(property));
        if (rowsChanged)
        {
            PropertyChanged?.Invoke(this, new(nameof(GridRows)));
            PropertyChanged?.Invoke(this, new(nameof(Plan)));
        }
    }
    private static string StatusLabel(AppRow row, DateTimeOffset now) =>
        RowPresentation.CanReviewOwnUpdate(row, now) || RowPresentation.CanReviewHere(row, now) || RowPresentation.CanReviewPublisher(row, now)
            ? RowPresentation.NativeActionLabel(row)
            : RowPresentation.HasPageAction(row, now) ? AppDetailsAction.For(row, now).Label.TrimEnd('↗', ' ')
            : RowPresentation.Status(row, now);

    // Display ordering only. Update claims always use the native WinGet comparator.
    private static int CompareDisplayVersions(string a, string b)
    {
        var left = System.Text.RegularExpressions.Regex.Matches(a, @"\d+|\D+");
        var right = System.Text.RegularExpressions.Regex.Matches(b, @"\d+|\D+");
        for (var i = 0; i < Math.Min(left.Count, right.Count); i++)
        {
            var x = left[i].Value; var y = right[i].Value;
            var result = BigInteger.TryParse(x, out var numberX) && BigInteger.TryParse(y, out var numberY)
                ? numberX.CompareTo(numberY) : StringComparer.CurrentCultureIgnoreCase.Compare(x, y);
            if (result != 0) return result;
        }
        return left.Count.CompareTo(right.Count);
    }
}
