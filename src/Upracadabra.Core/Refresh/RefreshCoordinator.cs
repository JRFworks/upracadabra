using Upracadabra.Core.Inventory;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Store;

namespace Upracadabra.Core.Refresh;

public sealed record RefreshOptions(int Concurrency = 4, TimeSpan? OperationBudget = null, TimeSpan? TotalBudget = null);
public enum RefreshPhase { Inventory, CatalogSource, CatalogComparison, DesktopStore, PackagedStore, RecheckingStore }
public sealed record ScanTally(int Completed, int Total, string? CurrentApp = null)
{
    public bool ReadingStoreList { get; init; }
    public string? RetryingStoreApp { get; init; }
}

// Each comparison phase owns its tracker. Out-of-order completions remove
// only their own work, including when two registrations have the same name.
public sealed class ScanActivity(int total, IReadOnlyList<InventoryLink>? links = null)
{
    private readonly LinkedList<string> active = new();
    private readonly Dictionary<string,string> owners = (links ?? []).ToDictionary(x => x.MemberKey, x => x.OwnerKey);
    private readonly Dictionary<string,int> remaining = (links ?? []).GroupBy(x => x.OwnerKey)
        .ToDictionary(g => g.Key, g => g.Count() + 1);
    private int completed;
    private TimeSpan? listStarted, listFinished;
    private string? retrying;
    public void SetReadingList(bool value, TimeSpan elapsed)
    {
        lock (active)
        {
            if (value) listStarted = elapsed;
            else listFinished = elapsed;
        }
    }
    // The Store reads one list per scan. Count only the overlap with the
    // time the scan was actually waiting, including a list cut short by its deadline.
    public TimeSpan ListWaitDuring(TimeSpan from, TimeSpan until)
    {
        lock (active)
        {
            if (listStarted is not { } start) return TimeSpan.Zero;
            if (start > from) from = start;
            if (listFinished is { } finish && finish < until) until = finish;
            return until > from ? until - from : TimeSpan.Zero;
        }
    }
    public void SetRetryingStoreApp(string? name) { lock (active) retrying = name; }
    public ScanTally Read()
    {
        lock (active) return new(completed, total - owners.Count, active.Last?.Value)
            { ReadingStoreList = listStarted.HasValue && !listFinished.HasValue, RetryingStoreApp = retrying };
    }
    public IDisposable Start(InstalledApp app, CancellationToken token)
    {
        var name = InstalledComponent.Identify(app)?.Title ?? app.Name;
        var key = owners.Count == 0 ? "" : InstalledInstanceKey.For(app);
        lock (active) return new Check(this, active.AddLast(name), owners.GetValueOrDefault(key, key), token);
    }
    private sealed class Check(ScanActivity owner, LinkedListNode<string> item, string key, CancellationToken token) : IDisposable
    {
        public void Dispose()
        {
            lock (owner.active)
            {
                if (item.List is null) return;
                owner.active.Remove(item);
                if (token.IsCancellationRequested) return;
                if (!owner.remaining.ContainsKey(key) || --owner.remaining[key] == 0) owner.completed++;
            }
        }
    }
}
public sealed record ScanTimings(DateTimeOffset StartedAt, TimeSpan Inventory, TimeSpan Source, TimeSpan Comparison, TimeSpan Desktop)
{
    // Only clock time that did not overlap other comparisons, so timings add up.
    public TimeSpan StoreWait { get; init; }
    public TimeSpan StoreListWait { get; init; }
    public TimeSpan StoreAppWait => StoreWait - StoreListWait;
    public TimeSpan Revalidation { get; init; }
    public int SourceRecords { get; init; }
    public int Installations { get; init; }
}
public sealed class RefreshCoordinator(IInventoryReader inventory, ICatalogResolver resolver, RefreshOptions? options = null,
    TimeProvider? timeProvider = null, Func<CancellationToken, Task>? refreshCatalog = null, IDesktopStoreChecks? desktopStore = null,
    ScanPreferences? preferences = null,
    Func<IReadOnlyDictionary<string,InstalledApp>, CancellationToken, IReadOnlyList<InventoryLink>>? groupInventory = null)
{
    public ScanPreferences Preferences { get; } = preferences ?? new();
    private volatile ScanActivity? tally;
    private volatile ScanActivity? storeTally;
    public ScanTally? StoreTally => storeTally?.Read();
    public ScanTally? Tally => tally?.Read();
    public ScanTimings? LastTimings { get; private set; }
    private readonly object gate = new();
    private CancellationTokenSource? active;
    private long generation;
    private (AppSnapshot Snapshot,long Generation,CancellationToken Cancellation)? preparedPublication;
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly RefreshOptions settings = options ?? new();
    private readonly ProviderWorkLimiter providerWork = inventory is InventoryReader composite ? composite.WorkLimiter : new(options?.Concurrency ?? 4);
    public AppSnapshot? CommittedSnapshot { get; private set; }

    public void RestoreSnapshot(AppSnapshot snapshot)
    {
        lock (gate)
        {
            if (active is not null || CommittedSnapshot is not null) throw new InvalidOperationException("Restore before the first refresh.");
            CommittedSnapshot = snapshot;
        }
    }

    private Task<T> InvokeProviderAsync<T>(Func<CancellationToken, Task<T>> provider, CancellationToken cancellationToken)
        => providerWork.InvokeAsync(provider, cancellationToken, settings.OperationBudget ?? TimeSpan.FromSeconds(30), clock);

    public Task<AppSnapshot> RefreshAsync(CancellationToken cancellationToken, IProgress<RefreshPhase>? progress = null)
        => RefreshAsync(cancellationToken,progress,deferPublication:false, allowStore: true);

    // UI callers retain coordinator state until their noncancellable publication phase starts.
    // Standalone refresh keeps its existing immediate-commit contract.
    public Task<AppSnapshot> PrepareRefreshAsync(CancellationToken cancellationToken, IProgress<RefreshPhase>? progress = null,
        bool allowStore = true) => RefreshAsync(cancellationToken,progress,deferPublication:true, allowStore);
    public void PublishPreparedSnapshot(AppSnapshot snapshot)
    {
        lock(gate)
        {
            if(preparedPublication is not {} prepared || !ReferenceEquals(prepared.Snapshot,snapshot) || prepared.Generation!=generation)
                throw new OperationCanceledException("Superseded prepared refresh.");
            preparedPublication=null;
            prepared.Cancellation.ThrowIfCancellationRequested();
            CommittedSnapshot=snapshot;
        }
    }
    private Task<AppSnapshot> RefreshAsync(CancellationToken cancellationToken, IProgress<RefreshPhase>? progress,
        bool deferPublication, bool allowStore)
    {
        CancellationTokenSource run; long id; AppSnapshot? previous;
        lock (gate)
        {
            active?.Cancel(); preparedPublication=null; tally=null; storeTally=null; run = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            active = run; id = ++generation; previous = CommittedSnapshot;
        }
        var checkStore = allowStore && Preferences.Current.CheckStore;
        return Task.Run(async () => { try { return await RunAsync(id, run, previous, progress, deferPublication, cancellationToken, checkStore); } finally { lock (gate) { if (ReferenceEquals(active, run)) active = null; } run.Dispose(); } }, CancellationToken.None);
    }

    private async Task<AppSnapshot> RunAsync(long id, CancellationTokenSource run, AppSnapshot? previous,
        IProgress<RefreshPhase>? progress, bool deferPublication, CancellationToken callerCancellation, bool checkStore)
    {
        using var total = new CancellationTokenSource(settings.TotalBudget ?? TimeSpan.FromSeconds(120), clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(run.Token, total.Token);
        var token = linked.Token; var started = clock.GetUtcNow();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan? inventoryEnd = null, sourceEnd = null, storeWaitStart = null;
        var rows = new System.Collections.Concurrent.ConcurrentDictionary<string, AppRow>();
        var warnings = new List<string>();
        IReadOnlyDictionary<string, InstalledApp> apps = new Dictionary<string, InstalledApp>();
        int? sourceRecords = null;
        IReadOnlyList<InventoryLink> links = [];
        StoreListSummary? storeList = null;
        var storeResults = new System.Collections.Concurrent.ConcurrentDictionary<string, StoreAssessment>();
        IStoreInventoryScan? storeScan = null;
        void MergeStoreResults()
        {
            foreach (var (key, observation) in storeResults)
            {
                if (rows.TryGetValue(key, out var row) && apps.TryGetValue(key, out var app) && ReferenceEquals(row.Installed, app))
                    rows[key] = AppStatusEvaluator.Evaluate(app, row.Catalog with { Store = observation }, clock.GetUtcNow());
            }
        }
        try
        {
            InventorySnapshot found;
            progress?.Report(RefreshPhase.Inventory);
            // Composite inventory already bounds each independent source through the shared work limiter.
            try { found = inventory is InventoryReader ? await inventory.ReadAsync(token) : await InvokeProviderAsync(inventory.ReadAsync, token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { found = new([], ["Reading installed apps timed out. Select Check now to try again."], clock.GetUtcNow()); }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) { found = new([], [$"Inventory unavailable (0x{error.HResult:X8})."], clock.GetUtcNow()); }
            // Consolidate before counting. Each comparison owns a single registration
            // throughout partial results, final publication and Store cross-checks.
            apps = InventoryReader.ForComparison(found.Apps);
            warnings.AddRange(found.CoverageWarnings);
            sourceRecords = found.SourceRecordCount ?? found.Apps.Count;
            if (found.Complete && groupInventory is not null)
            {
                // Optional Windows metadata must never block the actual scan.
                try
                {
                    var proposed = await providerWork.InvokeAsync(ct => Task.FromResult(groupInventory(apps, ct)),
                        token, TimeSpan.FromSeconds(2), clock);
                    var parents = proposed.Select(x => x.OwnerKey).ToHashSet();
                    links = proposed.GroupBy(x => x.MemberKey).Where(g => g.Count() == 1).Select(g => g.Single())
                        .Where(x => apps.ContainsKey(x.MemberKey) && apps.ContainsKey(x.OwnerKey)
                            && !parents.Contains(x.MemberKey)).ToArray();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception) { links = []; }
            }
            inventoryEnd = watch.Elapsed;
            if (!found.Complete && previous is not null)
                foreach (var old in previous.Rows)
                {
                    var key = InstalledInstanceKey.For(old.Installed);
                    if (!apps.ContainsKey(key))
                        rows[key] = Failed(old.Installed, "Previous installation retained because inventory coverage is incomplete.");
                }
            // Bypass both the Store lifecycle and the per-row fallback when disabled.
            var activeResolver = !checkStore && resolver is StoreSupplementingResolver combined
                ? combined.OtherSources : resolver;
            if (activeResolver is ICatalogRefreshLifecycle lifecycle) lifecycle.BeginRefresh(token);
            var combinedResolver = activeResolver as StoreSupplementingResolver;
            Task? storeWork = null;
            storeScan = combinedResolver?.InventoryScan;
            if (storeScan is not null && apps.Count != 0)
            {
                var checks = new ScanActivity(apps.Count, links);
                lock (gate) if (id == generation) storeTally = checks;
                // A prior offer can move the same installation up the queue.
                // It cannot provide a query identity or answer this scan.
                var previousOffers = previous?.Rows.Select(row => row.Catalog.Store).OfType<StoreAssessment>()
                    .Where(s => s.IdentityKind == StoreIdentityKind.MsixFamily && s.Outcome == StoreCheckOutcome.UpdateAvailable)
                    .Select(s => s.InstalledFingerprint).ToHashSet(StringComparer.Ordinal);
                // Store has its own bounded process slots. A slow list should not
                // occupy a WinGet worker or consume an individual app's deadline.
                storeWork = storeScan.ScanAsync(apps.Values.ToArray(), (app, assessment) =>
                {
                    if (!token.IsCancellationRequested) storeResults[InstalledInstanceKey.For(app)] = assessment;
                }, app => checks.Start(app, token), token, reading => checks.SetReadingList(reading, watch.Elapsed),
                    checks.SetRetryingStoreApp, previousOffers);
                _ = storeWork.ContinueWith(work => _ = work.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                activeResolver = combinedResolver!.OtherSources;
            }
            var catalogFailed = false;
            if (refreshCatalog is not null)
            {
                progress?.Report(RefreshPhase.CatalogSource);
                try { await InvokeProviderAsync(async ct => { await refreshCatalog(ct); return true; }, token); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { catalogFailed = true; warnings.Add("The WinGet catalog took too long to respond. Select Check now to try again."); }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) { catalogFailed = true; warnings.Add($"Public catalog refresh failed (0x{error.HResult:X8})."); }
            }
            sourceEnd = watch.Elapsed;
            var comparisons = new ScanActivity(apps.Count, links);
            lock (gate) if (id == generation) tally = comparisons;
            progress?.Report(RefreshPhase.CatalogComparison);
            await Parallel.ForEachAsync(apps, new ParallelOptions { MaxDegreeOfParallelism = settings.Concurrency, CancellationToken = token }, async (entry, iterationToken) =>
            {
                var (key, app) = entry;
                using var checking = comparisons.Start(app, iterationToken);
                AppRow row;
                if (catalogFailed && activeResolver is not ICatalogResolverWithSourceIsolation) row = Failed(app, "Public source check failed.");
                else
                {
                    CatalogResult? partial = null;
                    try { row = AppStatusEvaluator.Evaluate(app, await InvokeProviderAsync(ct => {
                        if (activeResolver is IProgressCatalogResolver incremental)
                            return incremental.ResolveWithProgressAsync(app, !catalogFailed, new InlineProgress<CatalogResult>(value => {
                                // Each callback closes over this exact row, operation and run.
                                // Expired/superseded actual work cannot mutate committed or later results.
                                if (ct.IsCancellationRequested || iterationToken.IsCancellationRequested) return;
                                Volatile.Write(ref partial, value);
                                rows[key] = AppStatusEvaluator.Evaluate(app, value, clock.GetUtcNow());
                            }), ct);
                        return catalogFailed ? ((ICatalogResolverWithSourceIsolation)activeResolver).ResolveAfterSourceFailureAsync(app, ct)
                            : activeResolver.ResolveAsync(app, ct);
                    }, iterationToken), clock.GetUtcNow()); }
                    catch (OperationCanceledException) when (!iterationToken.IsCancellationRequested)
                    {
                        row = Volatile.Read(ref partial) is { } retained
                            ? AppStatusEvaluator.Evaluate(app, retained with { Evidence = retained.Evidence + " Some sources timed out. Results from other sources are shown." }, clock.GetUtcNow())
                            : Failed(app, "Checking this app took too long.");
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception error) { row = Failed(app, $"Catalog check failed (0x{error.HResult:X8})."); }
                }
                iterationToken.ThrowIfCancellationRequested(); rows[key] = row;
            });
            if (storeWork is not null)
            {
                storeWaitStart = watch.Elapsed;
                if (!storeWork.IsCompleted)
                    progress?.Report(RefreshPhase.PackagedStore);
                try { await storeWork.WaitAsync(token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception) { warnings.Add("Microsoft Store checking was interrupted. Completed checks were retained."); }
                MergeStoreResults();
            }
            if (combinedResolver?.Pending is { } pending)
            {
                try
                {
                    var review = await InvokeProviderAsync(ct => pending.CompareAsync(rows.Values.ToArray(), ct), token);
                    if (review is not null)
                    {
                        storeList = review.Summary;
                        foreach (var offer in review.Offers)
                        {
                            var key = InstalledInstanceKey.For(offer.Installed);
                            if (apps.TryGetValue(key, out var app) && ReferenceEquals(app, offer.Installed))
                                rows[key] = offer;
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception) { storeList = new(null, 0); }
            }
            AddStoreWarnings(rows.Values, warnings);
            warnings.AddRange(rows.Values.SelectMany(row => row.Catalog.Observations)
                .Where(observation => observation.State is ObservationState.Failed or ObservationState.RateLimited or ObservationState.Stale)
                .Select(observation => observation.Binding.ProviderId).Distinct(StringComparer.Ordinal)
                .Select(provider => $"{provider}: some metadata checks are unavailable or stale; independent observations retained."));
        }
        catch (OperationCanceledException) when (total.IsCancellationRequested && !run.IsCancellationRequested)
        {
            warnings.Add("The scan timed out. Some apps couldn’t be checked. Select Check now to try again.");
            if (sourceRecords is null && previous is not null)
                foreach (var old in previous.Rows) rows[InstalledInstanceKey.For(old.Installed)] = Failed(old.Installed, "The scan timed out while reading installed apps.");
            foreach (var (key, app) in apps)
                rows.TryAdd(key, AppStatusEvaluator.Evaluate(app, new(MatchConfidence.None, CheckOutcome.NotChecked, null, VersionRelation.Unknown, clock.GetUtcNow(), "The scan timed out before this app could be checked."), clock.GetUtcNow()));
            MergeStoreResults();
            AddStoreWarnings(rows.Values, warnings);
        }
        run.Token.ThrowIfCancellationRequested();
        var snapshot = new AppSnapshot(rows.OrderBy(x => x.Value.Installed.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Value).ToList(), warnings,
            started, clock.GetUtcNow(), warnings.Count == 0) { StoreList = storeList, InventoryLinks = links };
        var comparisonEnd = watch.Elapsed;
        if (checkStore && desktopStore is not null)
        {
            progress?.Report(RefreshPhase.DesktopStore);
            snapshot = await desktopStore.CheckAsync(snapshot, run.Token);
            snapshot = snapshot with { CompletedAt = clock.GetUtcNow() };
        }
        var desktopEnd = watch.Elapsed;
        if (storeScan is not null && snapshot.Rows.Any(StoreScanValidation.IsPackagedOffer))
        {
            progress?.Report(RefreshPhase.RecheckingStore);
            try
            {
                snapshot = await InvokeProviderAsync(ct => storeScan.RevalidateAsync(snapshot, ct), run.Token);
            }
            catch (OperationCanceledException) when (run.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                snapshot = StoreScanValidation.WithdrawOffers(snapshot, clock.GetUtcNow());
            }
            snapshot = snapshot with { CompletedAt = clock.GetUtcNow() };
        }
        lock (gate)
        {
            if (id != generation) throw new OperationCanceledException("Superseded refresh.");
            run.Token.ThrowIfCancellationRequested();
            inventoryEnd ??= comparisonEnd;
            sourceEnd ??= comparisonEnd;
            var compareOnlyEnd = storeWaitStart ?? comparisonEnd;
            LastTimings = new(started, inventoryEnd.Value, sourceEnd.Value - inventoryEnd.Value,
                compareOnlyEnd - sourceEnd.Value, desktopEnd - comparisonEnd)
            {
                SourceRecords = sourceRecords ?? 0, Installations = apps.Count,
                StoreListWait = storeTally?.ListWaitDuring(compareOnlyEnd, comparisonEnd) ?? TimeSpan.Zero,
                StoreWait = comparisonEnd - compareOnlyEnd, Revalidation = watch.Elapsed - desktopEnd
            };
            if(deferPublication)preparedPublication=(snapshot,id,callerCancellation);else CommittedSnapshot = snapshot;
        }
        return snapshot;
    }

    private static void AddStoreWarnings(IEnumerable<AppRow> rows, List<string> warnings)
    {
        if (StoreWarning(rows) is { } warning) warnings.Add(warning);
    }

    public static string? StoreWarning(IEnumerable<AppRow> rows)
    {
        var missing = rows.Select(row => row.Catalog.Store)
            .OfType<StoreAssessment>()
            .Where(x => !x.IsCached && x.Outcome is StoreCheckOutcome.Unsupported or StoreCheckOutcome.Failed)
            .ToArray();
        if (missing.Length == 0) return null;
        var desktop = missing.Where(x => x.DesktopIssue.HasValue).ToArray();
        if (desktop.Length == 0)
            return "Some Microsoft Store checks are unavailable. Other sources were checked separately.";
        var count = desktop.Length == 1 ? "1 desktop app" : $"{desktop.Length} desktop apps";
        var reason = desktop.All(x => x.DesktopIssue == DesktopCatalogIssue.TermsRequired)
            ? $"Store matching for {count} needs approval of Microsoft’s terms."
            : desktop.All(x => x.DesktopIssue == DesktopCatalogIssue.AccessDenied)
                ? $"Windows denied Store catalog access for {count}."
                : $"The Store catalog was unavailable for {count}.";
        var other = missing.Length - desktop.Length;
        var additional = other == 0 ? "" : other == 1 ? " One other Store check was unavailable." : $" {other} other Store checks were unavailable.";
        return reason + additional;
    }

    private AppRow Failed(InstalledApp app, string reason) => AppStatusEvaluator.Evaluate(app,
        new(MatchConfidence.None, CheckOutcome.Failed, null, VersionRelation.Unknown, clock.GetUtcNow(), reason), clock.GetUtcNow());
    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
}
