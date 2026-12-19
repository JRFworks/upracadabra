using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Platform.Windows;

namespace Upracadabra.App;
internal static class PackagePreparationDiagnostic
{
    // Explicit exact-identity input profile. No confirmation, apply, download, install,
    // source refresh or source/legal acceptance is reachable from this method.
    internal static void Run(string targetFile,string directory)
    {
        using var mutex = new Mutex(false, @"Local\JRF.Upracadabra.Instance");
        var acquired = false;
        try { acquired = mutex.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
        try { RunAsync(targetFile,directory, acquired).GetAwaiter().GetResult(); }
        finally { if (acquired) mutex.ReleaseMutex(); }
    }
    private static async Task RunAsync(string targetFile,string directory, bool acquired)
    {
        Directory.CreateDirectory(directory);
        var target=JsonSerializer.Deserialize<PackagePreparationTarget>(await File.ReadAllTextAsync(targetFile))
            ??throw new InvalidDataException("Exact target input is missing.");
        if(target.Scope is not ("user" or "machine") || string.IsNullOrWhiteSpace(target.SourceId) || target.SourceId.Length>256
            || string.IsNullOrWhiteSpace(target.PackageId) || target.PackageId.Length>256
            || string.IsNullOrWhiteSpace(target.ProductCode)&&string.IsNullOrWhiteSpace(target.PackageFamilyName)
            || target.ProductCode?.Length>256 || target.PackageFamilyName?.Length>256)
            throw new InvalidDataException("Supply a bounded exact product/package identity and scope.");
        var started = DateTimeOffset.UtcNow;
        var steps = new List<AppUpdatePreparationStep>();
        InventorySnapshot? inventory = null; AppRow? row = null; AppUpdateReview? review = null;
        AppUpdatePreparationFailure? failure = null;
        string outcome = "Stopped";
        var guarded = new PreparationOnlyBackend(App.CreateProductionUpdateBackend(steps.Add));
        try
        {
            if (!acquired) throw new InvalidOperationException("Upracadabra is already active; the diagnostic did not read native state.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            inventory = await App.CreateInventoryReader().ReadAsync(timeout.Token);
            var exact = inventory.Apps.Where(x => x.Scope==target.Scope
                && (target.ProductCode is null || string.Equals(x.ProductCode,target.ProductCode,StringComparison.OrdinalIgnoreCase))
                && (target.PackageFamilyName is null || string.Equals(x.PackageFamilyName,target.PackageFamilyName,StringComparison.OrdinalIgnoreCase))).ToArray();
            if (exact.Length != 1) throw new InvalidOperationException($"Exact installation count={exact.Length}; no target was selected.");
            var resolver = DefaultMetadataProviders.CreateResolver(new WinGetClient());
            var catalog = await resolver.ResolveAsync(exact[0], timeout.Token);
            row = AppStatusEvaluator.Evaluate(exact[0], catalog, DateTimeOffset.UtcNow);
            if (row.Catalog.Latest?.SourceId!=target.SourceId || row.Catalog.Latest.PackageId!=target.PackageId)
                throw new InvalidOperationException("The exact current installation did not resolve uniquely to the requested source/package.");
            review = await new AppUpdateCoordinator(guarded).PrepareAsync(row, null, timeout.Token);
            outcome = review.SourceConsentRequired ? "StoppedSourceTerms" : "PreparedReadOnly";
        }
        catch (Exception error)
        {
            failure = AppUpdatePreparationFailure.FromException(error,
                steps.LastOrDefault()?.Stage ?? AppUpdatePreparationStage.Eligibility, steps);
        }
        var report = new
        {
            Profile = "exact-package-production-router", Target=target,
            StartedAt = started, CompletedAt = DateTimeOffset.UtcNow, Outcome = outcome,
            Runtime = RuntimeIdentity(), ReadOnly = true, SourceAgreementAcceptance = false,
            guarded.PrepareCalls, guarded.ApplyAttempts,
            Audit = "Prepare-only wrapper rejects Apply. This profile never calls Confirm, Apply, Upgrade, Install, Download, RefreshPackageCatalog, or accepts agreements. Counters cover wrapper calls, not independent native telemetry.",
            InventoryObservedAt = inventory?.ObservedAt, InventoryWarnings = inventory?.CoverageWarnings,
            Row = row, Steps = steps.ToArray(), Failure = failure,
            Review = review is null ? null : new
            {
                review.Fingerprint, review.SourceConsentRequired, review.SelectionMode, review.InstallerSignature,
                SelectedTarget = review.Row.Catalog.Latest, review.Row.Catalog.NativeTargetProof,
                SourceAgreementCount = review.SourceAgreements.Count, PackageAgreementCount = review.PackageAgreements.Count
            }
        };
        await File.WriteAllTextAsync(Path.Combine(directory, "package-read-only-preparation.json"),
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
    }
    private sealed record PackagePreparationTarget(string SourceId,string PackageId,string Scope,string? ProductCode,string? PackageFamilyName);
    private static object RuntimeIdentity()
    {
        using var process = Process.GetCurrentProcess();
        var executable = process.MainModule?.FileName;
        var assembly = typeof(App).Assembly;
        var sdk = typeof(Microsoft.Management.Deployment.PackageManager).Assembly;
        return new
        {
            Executable = executable, FileVersion = executable is null ? null : FileVersionInfo.GetVersionInfo(executable).FileVersion,
            ExecutableSha256 = executable is null ? null : Hash(executable), ManagedAssembly = assembly.Location,
            ManagedAssemblySha256 = Hash(assembly.Location), SdkAssembly = sdk.FullName, SdkAssemblySha256 = Hash(sdk.Location)
        };
    }
    private static string Hash(string path) { using var file = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(file)); }
    private sealed class PreparationOnlyBackend(IAppUpdateBackend productionRouter) : IAppUpdateBackend
    {
        public int PrepareCalls { get; private set; }
        public int ApplyAttempts { get; private set; }
        public Task<AppUpdateReview> PrepareAsync(AppRow row, IReadOnlyList<UpdateAgreement>? acceptedSourceTerms, CancellationToken ct)
        {
            if (acceptedSourceTerms is not null) throw new InvalidOperationException("Source agreement acceptance is forbidden in this diagnostic.");
            PrepareCalls++; return productionRouter.PrepareAsync(row, null, ct);
        }
        public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review, IProgress<AppUpdateProgress> progress, CancellationToken ct)
        { ApplyAttempts++; throw new InvalidOperationException("Apply is forbidden in this read-only diagnostic."); }
    }
}
