using System.Collections.Concurrent;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.Store;

namespace Upracadabra.Platform.Windows.Store;

public sealed class DesktopStoreChecks : IDesktopStoreChecks
{
    private readonly IDesktopApproval approval;
    private readonly Func<IDesktopCatalog> createCatalog;
    private readonly IStoreCliRunner runner;
    private readonly Func<InstalledApp, CancellationToken, Task<bool>> current;
    private readonly SemaphoreSlim native = new(1, 1);
    private readonly SemaphoreSlim operation = new(1, 1);
    private readonly TimeSpan budget;
    public bool Enabled { get; private set; }
    public bool ReviewRequired { get; private set; }
    private volatile ScanActivity? tally;
    public ScanTally? Tally => tally?.Read();

    public DesktopStoreChecks(string dataDirectory) : this(new LocalDesktopApproval(dataDirectory),
        () => new WindowsDesktopCatalog(), new WindowsStoreCliRunner(), new WindowsStoreRegistrationSource().IsRegistryCurrentAsync) { }

    internal DesktopStoreChecks(IDesktopApproval approval, Func<IDesktopCatalog> createCatalog, IStoreCliRunner runner,
        Func<InstalledApp, CancellationToken, Task<bool>> current, TimeSpan? budget = null)
    {
        this.approval = approval;
        this.createCatalog = createCatalog;
        this.runner = runner;
        this.current = current;
        this.budget = budget ?? TimeSpan.FromSeconds(90);
    }

    private async Task<byte[]?> LoadAsync(CancellationToken token)
    {
        try
        {
            var saved = await approval.ReadAsync(token);
            Enabled = saved is not null;
            return saved;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            Enabled = false;
            ReviewRequired = true;
            return null;
        }
    }

    public async Task InitializeAsync(CancellationToken token)
    {
        await operation.WaitAsync(token);
        try { await LoadAsync(token); }
        finally { operation.Release(); }
    }

    // A cancellation stops waiting immediately. Any outstanding WinRT operation continues
    // to hold both admission and its owners until it has actually finished.
    private async Task<T> WithCatalogAsync<T>(Func<IDesktopCatalog, Task<T>> use, CancellationToken token)
    {
        var work = Task.Run(async () =>
        {
            await native.WaitAsync(token);
            try
            {
                using var lease = NativeReadLifetime.Shared.Enter();
                token.ThrowIfCancellationRequested();
                var catalog = createCatalog();
                if (catalog.Accepted) throw new InvalidOperationException("Expected a fresh Store reference.");
                token.ThrowIfCancellationRequested();
                return await use(catalog);
            }
            finally { native.Release(); }
        });
        _ = work.ContinueWith(task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await work.WaitAsync(token);
    }

    private async Task<DesktopStoreTerms> TermsAsync(CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try { return await WithCatalogAsync(c => Task.FromResult(c.Terms), deadline.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException(); }
    }

    private bool noAgreement;

    public void Disable()
    {
        if (!operation.Wait(0)) throw new IOException("A Store check is still running.");
        try
        {
            approval.Clear();
            Enabled = ReviewRequired = noAgreement = false;
        }
        finally { operation.Release(); }
    }

    // Read only the source's agreement metadata before any inventory or Store
    // query. A preference alone never authorizes accepting an agreement.
    public async Task<bool> PrepareAsync(Func<DesktopStoreTerms, Task<bool>> confirm, CancellationToken token)
    {
        await operation.WaitAsync(token);
        try
        {
            noAgreement = false;
            var saved = await LoadAsync(token);
            var terms = await TermsAsync(token);
            if (terms.Reviewable && saved is not null && terms.Fingerprint().AsSpan().SequenceEqual(saved))
            {
                ReviewRequired = false;
                return true;
            }
            Enabled = false;
            if (saved is not null || ReviewRequired) approval.Clear();
            ReviewRequired = !terms.NoAgreement;
            if (terms.NoAgreement)
            {
                Enabled = noAgreement = true;
                return true;
            }
            if (!terms.Reviewable) throw new InvalidDataException("Unsupported source or agreement.");
            token.ThrowIfCancellationRequested();
            var accepted = await confirm(terms);
            token.ThrowIfCancellationRequested();
            if (!accepted) return false;
            if (await TermsAsync(token) != terms)
                throw new InvalidDataException("Terms changed during review.");
            await approval.SaveAsync(terms.Fingerprint(), token);
            ReviewRequired = false;
            Enabled = true;
            return true;
        }
        finally { operation.Release(); }
    }

    public async Task<AppSnapshot> CheckAsync(AppSnapshot snapshot, CancellationToken token)
    {
        await operation.WaitAsync(token);
        tally = null;
        try
        {
            var saved = noAgreement ? null : await LoadAsync(token);
            var now = DateTimeOffset.UtcNow;
            if (saved is null && !noAgreement) return DesktopStorePolicy.WithoutDesktopResults(snapshot, now);
            var candidates = DesktopStorePolicy.Candidates(snapshot, now);
            if (candidates.Length == 0) return snapshot;
            var completed = new ConcurrentDictionary<AppRow, StoreAssessment>(ReferenceEqualityComparer.Instance);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(budget);
            try
            {
                var work = CheckGroupAsync(snapshot, candidates, saved, completed, deadline.Token);
                _ = work.ContinueWith(done => _ = done.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return await work.WaitAsync(deadline.Token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                var failure = error as DesktopCatalogException ?? (deadline.IsCancellationRequested
                    ? new DesktopCatalogException(DesktopCatalogIssue.Search, "The desktop Store check timed out.")
                    : DesktopCatalogException.Failure(DesktopCatalogIssue.Connection, error.HResult));
                if (failure.Issue == DesktopCatalogIssue.TermsRequired)
                {
                    Enabled = noAgreement = false;
                    ReviewRequired = true;
                    approval.Clear();
                }
                var results = new Dictionary<AppRow, StoreAssessment>(ReferenceEqualityComparer.Instance);
                foreach (var row in candidates)
                    results[row] = completed.TryGetValue(row, out var verified) ? verified :
                        DesktopStorePolicy.Unverified(row.Catalog.Store!, failure.Issue, failure.Message);
                return DesktopStorePolicy.Replace(snapshot, results, DateTimeOffset.UtcNow);
            }
            finally { deadline.Cancel(); }
        }
        finally { operation.Release(); }
    }

    private async Task<AppSnapshot> CheckGroupAsync(AppSnapshot scan, AppRow[] candidates, byte[]? saved,
        ConcurrentDictionary<AppRow, StoreAssessment> results, CancellationToken token)
    {
        var valid = new List<Guid>();
        foreach (var row in candidates)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (await current(row.Installed, token)) valid.Add(Guid.Parse(row.Installed.ProductCode!));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            { /* Ignore just the inaccessible installation. */ }
        }
        var records = await WithCatalogAsync<IReadOnlyList<StoreDesktopRegistration>?>(async catalog =>
        {
            var terms = catalog.Terms;
            // This is a new reference. Revalidate even if the scan took a long time.
            if (saved is null ? !terms.NoAgreement : !terms.Reviewable || !terms.Fingerprint().AsSpan().SequenceEqual(saved))
                return null;
            if (valid.Count == 0) return [];
            try
            {
                token.ThrowIfCancellationRequested();
                if (saved is not null)
                {
                    catalog.Accepted = true;
                    if (!catalog.Accepted) throw new InvalidOperationException();
                }
                return await catalog.FindAsync(valid, token);
            }
            finally { catalog.Accepted = false; }
        }, token);
        token.ThrowIfCancellationRequested();
        if (records is null)
        {
            Enabled = noAgreement = false;
            ReviewRequired = true;
            approval.Clear();
            return DesktopStorePolicy.WithoutDesktopResults(scan, DateTimeOffset.UtcNow);
        }

        var allowed = valid.ToHashSet();
        var uniqueIds = records.GroupBy(x => x.ProductId, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unique = records.Where(r => Guid.TryParse(r.ProductCode, out var code) && allowed.Contains(code))
            .GroupBy(r => Guid.Parse(r.ProductCode)).Where(g => g.Count() == 1 && uniqueIds.Contains(g.Single().ProductId))
            .Where(g => !string.IsNullOrWhiteSpace(g.Single().DisplayName))
            .ToDictionary(g => g.Key, g => g.Single());
        var source = new MatchedRegistrations(unique.Values.ToArray(), current);
        var provider = new StoreUpdateProvider(runner, new WindowsStoreIdentityReader(source));
        provider.Reset(token);
        var checks = new ScanActivity(candidates.Length);
        tally = checks;
        await Parallel.ForEachAsync(candidates,
            new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 2 }, async (row, ct) =>
        {
            var app = row.Installed;
            using var checking = checks.Start(app, ct);
            if (!unique.ContainsKey(Guid.Parse(app.ProductCode!)))
            {
                results[row] = row.Catalog.Store! with { Outcome = StoreCheckOutcome.Unknown, DesktopIssue = null,
                    QueryIdentity = "", RegistrationIdentity = "", ProductPage = null, CatalogSourceId = null,
                    OfferedVersion = null, Reason = "No unique Microsoft Store match for this installation." };
            }
            else results[row] = await provider.CheckAsync(app, ct);
        });
        token.ThrowIfCancellationRequested();
        return DesktopStorePolicy.Replace(scan, results, DateTimeOffset.UtcNow);
    }

    private sealed class MatchedRegistrations(StoreDesktopRegistration[] records,
        Func<InstalledApp, CancellationToken, Task<bool>> current) : IStoreRegistrationSource
    {
        public void Reset(CancellationToken token) { }
        public Task<IReadOnlyList<StoreDesktopRegistration>> ReadDesktopAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<StoreDesktopRegistration>>(records);
        public Task<IReadOnlyList<StoreMsixRegistration>> ReadPackagesAsync(string family, CancellationToken token) =>
            throw new InvalidOperationException("Packaged apps are checked separately.");
        public Task<bool> IsRegistryCurrentAsync(InstalledApp app, CancellationToken token) => current(app, token);
    }
}
