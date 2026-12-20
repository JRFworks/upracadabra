using System.Collections.Concurrent;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Store;

namespace Upracadabra.Platform.Windows.Store;

public sealed partial class StoreUpdateProvider
{
    public async Task ScanAsync(IReadOnlyList<InstalledApp> apps, Action<InstalledApp, StoreAssessment> publish,
        Func<InstalledApp, IDisposable> track, CancellationToken token, Action<bool>? readingList = null)
    {
        token.ThrowIfCancellationRequested();
        Session current;
        lock (gate) current = session;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, current.Token);
        var options = new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = linked.Token };
        var probes = new ConcurrentBag<Probe>();

        // The first signed registration starts the list while we establish identity
        // for the rest. Collect all identities before deciding whether a name is unique.
        await Parallel.ForEachAsync(apps, options, async (app, ct) =>
        {
            var probe = await ReadProbeAsync(app, current);
            ct.ThrowIfCancellationRequested();
            if (probe.Identity is null)
            {
                using var item = track(app);
                publish(app, probe.Proof);
            }
            else probes.Add(probe);
        });

        PendingPackage[]? list = null;
        if (current.Pending is { IsValueCreated: true } pending)
        {
            readingList?.Invoke(true);
            try { list = await pending.Value.WaitAsync(linked.Token); }
            finally { readingList?.Invoke(false); }
        }
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in list ?? [])
        {
            var matches = current.Signed.Where(x => Matches(entry, x.Value)).Take(2).ToArray();
            if (matches.Length == 1) listed.Add(matches[0].Key);
        }

        // Preserve confirmed offers first if the total scan budget runs short.
        // Absence from a bulk list is never proof that an app is current.
        await Parallel.ForEachAsync(probes.OrderByDescending(p => listed.Contains(p.Proof.InstalledFingerprint)), options,
            async (probe, ct) =>
            {
                using var item = track(probe.App);
                StoreAssessment result;
                if (listed.Contains(probe.Proof.InstalledFingerprint))
                {
                    result = await StillInstalledAsync(probe.App, probe.Identity!, ct)
                        ? probe.Proof with
                        {
                            Outcome = StoreCheckOutcome.UpdateAvailable, FromPendingList = true, CheckedAt = clock.GetUtcNow(),
                            Reason = "Store pending list matched this signed registration."
                        }
                        : RegistrationChanged(probe.Proof);
                }
                else result = await QueryAsync(probe, ct);
                ct.ThrowIfCancellationRequested();
                publish(probe.App, result);
            });
    }

    public async Task<AppSnapshot> RevalidateAsync(AppSnapshot snapshot, CancellationToken token)
    {
        Session current;
        lock (gate) current = session;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, current.Token);
        var changed = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        // These are local, independent Windows registration reads. Use the same
        // bound as initial inventory and never run another Store query here.
        await Parallel.ForEachAsync(snapshot.Rows.Where(StoreScanValidation.IsPackagedOffer),
            new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = linked.Token }, async (row, ct) =>
            {
                var proof = row.Catalog.Store!;
                if (!current.Registrations.TryGetValue(proof.InstalledFingerprint, out var identity) ||
                    proof.RegistrationIdentity != identity.RegistrationIdentity || proof.QueryIdentity != identity.QueryIdentity ||
                    !await StillInstalledAsync(row.Installed, identity, ct))
                    changed.TryAdd(proof.InstalledFingerprint, 0);
            });
        linked.Token.ThrowIfCancellationRequested();
        return changed.IsEmpty ? snapshot : StoreScanValidation.WithdrawOffers(snapshot, clock.GetUtcNow(),
            changed.Keys.ToHashSet(StringComparer.Ordinal));
    }

    private async Task<bool> StillInstalledAsync(InstalledApp app, StoreInstalledIdentity identity, CancellationToken token)
    {
        try { return await identities.IsCurrentAsync(app, identity, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return false; }
    }

    private static StoreAssessment RegistrationChanged(StoreAssessment proof) => proof with
    {
        Outcome = StoreCheckOutcome.Unknown, OfferedVersion = null,
        Reason = "Windows changed or could not verify the installed registration. Check again."
    };
}
