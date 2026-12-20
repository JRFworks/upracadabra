using Upracadabra.Core.Inventory;
using Upracadabra.Core.Store;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using System.Collections.Concurrent;

namespace Upracadabra.Platform.Windows.Store;

public sealed partial class StoreUpdateProvider : IStoreUpdateProvider, IStoreListReader, IStoreInventoryScan
{
    private readonly IStoreCliRunner runner;
    private readonly IStoreInstalledIdentityReader identities;
    private readonly TimeProvider clock;
    private readonly object gate = new();
    private Session session;
    private sealed class Session
    {
        public readonly CancellationTokenSource Cancellation;
        public readonly CancellationToken Token;
        public Session(IStoreCliRunner runner, CancellationToken cancellationToken)
        { Runner = runner; Cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); Token = Cancellation.Token; }
        public readonly ConcurrentDictionary<string, Lazy<Task<StoreAssessment>>> Checks = new();
        public Lazy<Task<Capability>>? Capability;
        public Lazy<Task<PendingPackage[]?>>? Pending;
        public readonly ConcurrentDictionary<string, StoreInstalledIdentity> Registrations = new();
        public readonly ConcurrentDictionary<string, StoreInstalledIdentity> Signed = new();
        public IStoreCliRunner Runner { get; }
    }
    private sealed record Capability(StoreCheckOutcome Outcome, string Version, string Reason);
    public StoreUpdateProvider(IStoreCliRunner runner, IStoreInstalledIdentityReader identities, TimeProvider? timeProvider = null)
    {
        this.runner = runner; this.identities = identities; clock = timeProvider ?? TimeProvider.System;
        session = NewSession(default); identities.Reset(session.Token);
    }
    private Session NewSession(CancellationToken token)
    {
        var created = new Session(runner, token);
        created.Capability = new(() => DetectAsync(created), LazyThreadSafetyMode.ExecutionAndPublication);
        created.Pending = new(() => ReadPendingAsync(created), LazyThreadSafetyMode.ExecutionAndPublication);
        return created;
    }
    public void Reset(CancellationToken cancellationToken = default)
    {
        Session old;
        lock (gate) { old = session; var fresh = NewSession(cancellationToken); identities.Reset(fresh.Token); session = fresh; }
        old.Cancellation.Cancel();
        old.Cancellation.Dispose();
    }
    public Task<StoreAssessment> CheckAsync(InstalledApp app, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested(); Session current; lock (gate) current = session;
        var key = UpdatePlanningRequest.Fingerprint(app);
        var work = current.Checks.GetOrAdd(key, _ => new(() => CheckCoreAsync(app, current), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        return work.WaitAsync(cancellationToken);
    }
    private async Task<Capability> DetectAsync(Session current)
    {
        var token = current.Token;
        try
        {
            var root = await current.Runner.RunAsync(new(StoreCliOperation.Help), token);
            var scoped = await current.Runner.RunAsync(new(StoreCliOperation.ScopedHelp), token);
            if (root.TimedOut || scoped.TimedOut || root.Truncated || scoped.Truncated || root.ExitCode != 0 || scoped.ExitCode != 0
                || !string.IsNullOrWhiteSpace(root.Error) || !string.IsNullOrWhiteSpace(scoped.Error))
                return new(StoreCheckOutcome.Failed, "unknown", "Microsoft Store checking could not establish its read-only command contract.");
            var version = StoreCliProtocol.Version(root) ?? "unknown";
            return StoreCliProtocol.IsSupported(root, scoped) ? new(StoreCheckOutcome.Current, version, "Reviewed read-only CLI contract.")
                : new(StoreCheckOutcome.Unsupported, version, "Microsoft Store checking is unavailable for this CLI version or command format.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (FileNotFoundException) { return new(StoreCheckOutcome.Unsupported, "unknown", "The consumer Microsoft Store CLI is not available."); }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode is 2 or 3)
        { return new(StoreCheckOutcome.Unsupported, "unknown", "The consumer Microsoft Store CLI is not available."); }
        catch (Exception error) { return new(StoreCheckOutcome.Failed, "unknown", $"Microsoft Store capability check failed (0x{error.HResult:X8})."); }
    }
    private sealed record Probe(InstalledApp App, StoreInstalledIdentity? Identity, StoreAssessment Proof);

    private async Task<StoreAssessment> CheckCoreAsync(InstalledApp app, Session current)
    {
        var probe = await ReadProbeAsync(app, current);
        if (probe.Identity is null) return probe.Proof;
        if (current.Pending!.IsValueCreated) await current.Pending.Value.WaitAsync(current.Token);
        return await QueryAsync(probe, current.Token);
    }

    private async Task<Probe> ReadProbeAsync(InstalledApp app, Session current)
    {
        var token = current.Token; var version = "unknown";
        try
        {
            var capability = await current.Capability!.Value; token.ThrowIfCancellationRequested(); version = capability.Version;
            if (capability.Outcome != StoreCheckOutcome.Current) return new(app, null, Unresolved(app, capability.Outcome, version, capability.Reason));
            if (app.ConflictingVersions || app.IdentityEvidenceIncomplete || app.HasConflictingKnownChannels || string.IsNullOrWhiteSpace(app.InstalledVersion))
                return new(app, null, Unresolved(app, StoreCheckOutcome.Unknown, version, "Installed identity evidence is incomplete or conflicting."));
            var identity = await identities.ReadAsync(app, token); token.ThrowIfCancellationRequested();
            if (identity is null) return new(app, null, Unresolved(app, StoreCheckOutcome.Unknown, version, "This installation has no proven exact Store query identity."));
            var proof = Assessment(app, identity, StoreCheckOutcome.Current, version, "Exact identity check pending.");
            if (identity.QueryIdentity == PowerToysStore.Sku && (!PowerToysStore.IsSupported(app) || identity.DisplayName != PowerToysStore.StoreName)
                || PowerToysStore.IsSupported(app) && identity.QueryIdentity != PowerToysStore.Sku
                || StorePreferencePolicy.GetOpinion(app, ProbeCatalog(proof), clock.GetUtcNow()) != StoreCheckOutcome.Current
                || string.IsNullOrWhiteSpace(identity.DisplayName) || identity.DisplayName.Length > 512 || identity.DisplayName.Any(char.IsControl))
                return new(app, null, proof with { Outcome = StoreCheckOutcome.Unknown, Reason = "The Store identity did not bind this exact installation." });
            if (identity.Kind == StoreIdentityKind.MsixFamily)
                current.Registrations[proof.InstalledFingerprint] = identity;
            if (identity.Kind == StoreIdentityKind.MsixFamily && !string.IsNullOrWhiteSpace(identity.StorePublisher))
            {
                current.Signed[proof.InstalledFingerprint] = identity;
                _ = current.Pending!.Value;
            }
            return new(app, identity, proof);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (DesktopCatalogException error) when (app.PackageFamilyName is null && app.InstallerType != "msix")
        {
            token.ThrowIfCancellationRequested();
            return new(app, null, Unresolved(app, StoreCheckOutcome.Failed, version, error.Message) with
                { DesktopIssue = error.Issue, QueryIdentity = "" });
        }
        catch (Exception error) { return new(app, null, Unresolved(app, StoreCheckOutcome.Failed, version, $"Microsoft Store check failed (0x{error.HResult:X8}).")); }
    }
    private async Task<StoreAssessment> QueryAsync(Probe probe, CancellationToken token, bool retry = false)
    {
        var (app, _, proof) = probe;
        var identity = probe.Identity!;
        var version = proof.CliVersion;
        try
        {
            token.ThrowIfCancellationRequested();
            var response = await runner.RunAsync(new(StoreCliOperation.Query, identity.QueryIdentity), token); token.ThrowIfCancellationRequested();
            var opinion = StoreCliProtocol.ParseScoped(identity.QueryIdentity, identity.DisplayName, response,
                verifiedDesktop: identity.Kind == StoreIdentityKind.DesktopProduct);
            if (!retry && opinion.Outcome != StoreCheckOutcome.UpdateAvailable && StoreCliProtocol.IsClipchamp(identity))
                opinion = await CrossCheckClipchampAsync(identity, opinion, token);
            if (opinion.Outcome is StoreCheckOutcome.Current or StoreCheckOutcome.UpdateAvailable && !await identities.IsCurrentAsync(app, identity, token))
                return proof with { Outcome = StoreCheckOutcome.Unknown, Reason = "The installed registration changed during the Store check." };
            token.ThrowIfCancellationRequested();
            return Assessment(app, identity, opinion.Outcome, version, opinion.Reason) with
            {
                TimedOut = response.TimedOut && opinion.Outcome == StoreCheckOutcome.Failed
            };
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            return proof with { Outcome = StoreCheckOutcome.Failed, Reason = $"Microsoft Store check failed (0x{error.HResult:X8})." };
        }
    }
    private StoreAssessment Assessment(InstalledApp app, StoreInstalledIdentity identity, StoreCheckOutcome outcome, string version, string reason)
        => new(outcome, StorePreferencePolicy.RuleId, version, UpdatePlanningRequest.Fingerprint(app), identity.Kind,
            identity.QueryIdentity, identity.RegistrationIdentity, identity.InstalledVersion, identity.Scope, identity.Architecture, clock.GetUtcNow(), reason)
        { CatalogSourceId = identity.CatalogSourceId, ProductPage = StorePreferencePolicy.IsProductId(identity.QueryIdentity)
            ? new Uri("https://apps.microsoft.com/detail/" + identity.QueryIdentity) : null };
    private StoreAssessment Unresolved(InstalledApp app, StoreCheckOutcome outcome, string version, string reason)
        => new(outcome, StorePreferencePolicy.RuleId, version, UpdatePlanningRequest.Fingerprint(app),
            app.InstallerType == "msix" ? StoreIdentityKind.MsixFamily : StoreIdentityKind.DesktopProduct,
            app.PackageFamilyName ?? app.ProductCode ?? "", "", app.InstalledVersion ?? "", app.Scope ?? "unknown", app.Architecture ?? "unknown", clock.GetUtcNow(), reason);
    private static CatalogResult ProbeCatalog(StoreAssessment proof) => new(MatchConfidence.None, CheckOutcome.NotChecked,
        null, VersionRelation.Unknown, proof.CheckedAt, "Store identity validation") { Store = proof };
}
