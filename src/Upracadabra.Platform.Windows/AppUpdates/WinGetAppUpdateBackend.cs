using Microsoft.Management.Deployment;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Upracadabra.Platform.Windows.AppUpdates;

/// <summary>Separate, explicitly confirmed mutation boundary. Scans never use this class.</summary>
public sealed class WinGetAppUpdateBackend(INativeProductIdentityGuard? identityGuard = null,
    Action<AppUpdatePreparationStep>? diagnostic = null, UpdateAttemptCoordinator? attempts = null,Func<IReadOnlyList<AppUpdateReview>,ElevationBatchSession>? createElevationBatch=null, DependencyUpdateFlow? dependencyFlow=null) : IAppUpdateBackend, IInitialNativeTargetIssuer, IConfirmedUpdateBatchBackend, IDependencyBatchBoundary
{
    private readonly object elevationGate=new();private ElevationBatchSession? elevationBatch;
    public IAsyncDisposable BeginConfirmedBatch(IReadOnlyList<AppUpdateReview> reviews)
    {
        if(createElevationBatch is null)return EmptyUpdateBatchScope.Instance;
        lock(elevationGate){if(elevationBatch is not null)throw new InvalidOperationException("A confirmed native batch is already active.");var session=createElevationBatch(reviews);elevationBatch=session;return new ElevationLease(this,session);}
    }
    public async Task DrainDependencyWorkersAsync()
    {ElevationBatchSession? session;lock(elevationGate)session=elevationBatch;if(session is not null)await session.DisposeAsync();}
    private sealed class ElevationLease(WinGetAppUpdateBackend owner,ElevationBatchSession session):IAsyncDisposable
    {
        private int disposed;
        public async ValueTask DisposeAsync(){if(Interlocked.Exchange(ref disposed,1)!=0)return;try{await session.DisposeAsync();}finally{lock(owner.elevationGate)if(ReferenceEquals(owner.elevationBatch,session))owner.elevationBatch=null;}}
    }
    private readonly INativeProductIdentityGuard identityGuard = identityGuard ?? new NativeProductIdentityGuard();
    private sealed record Resolved(PackageManager Manager, CatalogPackage? Package, PackageVersionId? Key,
        InstallOptions? Options, AppUpdateReview Review, MsiUpgradeIdentity? OriginalMsi = null, PackageCatalog? Catalog = null,
        bool SupportsMsiCodes = false, bool SupportsRuntimeRestart = false, PythonSetupProof? Python = null);
    private sealed record LocalInstalledSnapshot(string Id,string Version,string Channel,string InstallerType,string Scope);
    private sealed record MsixFacts(string Version, string Architecture);
    private readonly ConditionalWeakTable<AppUpdateReview, InitialSelectionIssuance> initialSelections = new();
    private sealed record InitialSelectionIssuance(AppRow Original, string InputFingerprint, string ReviewFingerprint);
    private static string InputFingerprint(AppRow row) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(row))));
    public bool TryConsumeInitialSelection(AppRow original, AppUpdateReview returnedReview)
    {
        if (!initialSelections.TryGetValue(returnedReview, out var stamp)) return false;
        initialSelections.Remove(returnedReview);
        return ReferenceEquals(stamp.Original, original) && stamp.InputFingerprint == InputFingerprint(original)
            && stamp.ReviewFingerprint == returnedReview.Fingerprint;
    }

    public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? acceptedSourceTerms,CancellationToken cancellationToken)
    {
        if(UpdaterDependencyPolicy.IsDependency(row.Installed,row.Catalog.Latest?.SourceId,row.Catalog.Latest?.PackageId)
            &&UpdaterDependencyPolicy.Bind(row.Installed,row.Catalog.Latest?.SourceId,row.Catalog.Latest?.PackageId,row.Catalog.Latest?.Version) is null)
            throw new InvalidOperationException("This App Installer target has no reviewed Windows identity mapping. No installer started.");
        return attempts is null?PrepareCoreAsync(row,acceptedSourceTerms,cancellationToken)
            :attempts.PrepareAsync(row.Installed,()=>PrepareCoreAsync(row,acceptedSourceTerms,cancellationToken),cancellationToken);
    }
    private async Task<AppUpdateReview> PrepareCoreAsync(AppRow row, IReadOnlyList<UpdateAgreement>? acceptedSourceTerms, CancellationToken cancellationToken)
    {
        var inputFingerprint = InputFingerprint(row);
        var review = (await ResolveAsync(row, acceptedSourceTerms, cancellationToken)).Review;
        if (row.Catalog.NativeTargetProof is null && review.Row.Catalog.NativeTargetProof is not null && !review.SourceConsentRequired)
            initialSelections.Add(review, new(row, inputFingerprint, review.Fingerprint));
        return review;
    }

    private async Task<Resolved> ResolveAsync(AppRow row, IReadOnlyList<UpdateAgreement>? acceptedSourceTerms, CancellationToken ct)
    {
        using var nativeRead = Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.Enter();
        var trace = new PreparationTrace(diagnostic);
        try { return await ResolveCoreAsync(row, acceptedSourceTerms, ct, trace); }
        catch (OperationCanceledException) { throw; }
        catch (AppUpdatePreparationException) { throw; }
        catch (Exception error) { throw new AppUpdatePreparationException(AppUpdatePreparationFailure.FromException(error, trace.Stage, trace.Steps), error); }
    }
    private async Task<Resolved> ResolveCoreAsync(AppRow row, IReadOnlyList<UpdateAgreement>? acceptedSourceTerms, CancellationToken ct, PreparationTrace trace)
    {
        if (FirefoxPrivacyPolicy.BlocksNative(row)) throw new InvalidOperationException(FirefoxPrivacyPolicy.BlockedReason);
        if (row.Catalog.VendorTarget is not null) throw new InvalidOperationException("Vendor authority cannot enter the native backend.");
        trace.Begin(AppUpdatePreparationStage.Eligibility, "Checking the exact original inventory row.");
        if (!AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow)) throw new InvalidOperationException("Refresh this application's check before reviewing an update.");
        ct.ThrowIfCancellationRequested();
        trace.Complete("Exact row is eligible and fresh.");
        trace.Begin(AppUpdatePreparationStage.InstalledIdentity, "Re-reading source-owned installed identity evidence.");
        // Prepare and Apply both re-enter this exact fresh product guard before native work.
        await identityGuard.ValidateAsync(row.Installed, row.Catalog.Latest!.PackageId, ct);
        trace.Complete("Fresh installed identity evidence agrees.");
        trace.Begin(AppUpdatePreparationStage.SourceConnection, "Connecting to the predefined source without background refresh.");
        var manager = new PackageManager();
        var source = manager.GetPredefinedPackageCatalog(PredefinedPackageCatalog.OpenWindowsCatalog);
        if (source.Info.Id != ManifestResolver.PublicSourceId || source.Info.Origin != PackageCatalogOrigin.Predefined)
            throw new InvalidOperationException("The Microsoft WinGet catalog is unavailable.");
        var sourceTerms = CopyNative(source.SourceAgreements).Select(x => new UpdateAgreement(x.Label, x.Text, x.Url)).ToArray();
        if (acceptedSourceTerms is not null && !sourceTerms.SequenceEqual(acceptedSourceTerms))
            throw new InvalidOperationException("Source terms changed. Review them again.");
        source.AcceptSourceAgreements = acceptedSourceTerms is not null;
        source.PackageCatalogBackgroundUpdateInterval = TimeSpan.Zero;
        var connection = await source.ConnectAsync().AsTask(); ct.ThrowIfCancellationRequested();
        trace.Complete($"Source={source.Info.Id}; updated={source.Info.LastUpdateTime:O}; terms={sourceTerms.Length}", connection.Status.ToString(), connection.ExtendedErrorCode?.HResult);
        if (connection.Status == ConnectResultStatus.SourceAgreementsNotAccepted && acceptedSourceTerms is null)
            return new(manager, null, null, null, new(row, row.Installed.Publisher, sourceTerms, [], true, DateTimeOffset.UtcNow));
        if (connection.Status != ConnectResultStatus.Ok)
            throw trace.NativeFailure("WinGet source connection failed. Refresh or use its official page.", connection.Status.ToString(), connection.ExtendedErrorCode?.HResult);
        if (DateTimeOffset.UtcNow - source.Info.LastUpdateTime > TimeSpan.FromHours(24))
            throw new InvalidOperationException("Catalog check is stale. Refresh first.");

        // Re-read the exact local registration before allowing native ARP-version mapping.
        // This proves the observed raw version has not changed; matching display names
        // and guessing the version/architecture from registry view are never sufficient.
        trace.Begin(AppUpdatePreparationStage.LocalInstallation, "Finding the one exact local registration.");
        var local = await FindLocalInstallationAsync(manager, row, ct, trace);
        var expected = row.Installed;
        if (local.Version != expected.InstalledVersion || local.Channel != expected.Channel)
            throw new InvalidOperationException("Installed version or channel changed. Refresh first.");
        var installedType = local.InstallerType.ToLowerInvariant();
        if (!AppUpdateGuards.IsSupportedInstallerType(installedType))
            throw new InvalidOperationException("Installed technology is not supported for an in-app update.");
        var installedScope = NormalizeScope(local.Scope);
        MsixFacts? msix = null;
        if (installedType == "msix")
        {
            msix = ReadCurrentUserMsix(expected.PackageFamilyName, ct);
            if (msix.Version != local.Version) throw new InvalidOperationException("Current-user package version changed. Refresh first.");
            if (installedScope is not ("unknown" or "user")) throw new InvalidOperationException("Current-user package scope conflicts with WinGet.");
            installedScope = "user";
        }
        if (installedScope is not ("user" or "machine"))
            throw new InvalidOperationException("Installed scope is not established. Use the official page.");
        if (expected.Scope is not null && expected.Scope != installedScope)
            throw new InvalidOperationException("Installed scope changed. Refresh first.");
        var currentFacts = new FreshInstalledUpdateFacts(local.Version, local.Channel, installedScope, msix?.Architecture ?? "unknown", installedType, true);

        trace.Complete($"Local={local.Id}; raw={local.Version}; channel={local.Channel}; scope={installedScope}; type={installedType}");
        trace.Begin(AppUpdatePreparationStage.CatalogCorrelation, "Correlating the exact package in the proven installed scope.");
        var compositeOptions = new CreateCompositePackageCatalogOptions {
            CompositeSearchBehavior = CompositeSearchBehavior.RemotePackagesFromAllCatalogs,
            InstalledScope = StrictScope(installedScope)
        };
        compositeOptions.Catalogs.Add(source);
        var connected = await manager.CreateCompositePackageCatalog(compositeOptions).ConnectAsync().AsTask(); ct.ThrowIfCancellationRequested();
        if (connected.Status != ConnectResultStatus.Ok)
            throw trace.NativeFailure("WinGet could not correlate this installation. Refresh or use its official page.", connected.Status.ToString(), connected.ExtendedErrorCode?.HResult);
        trace.Complete("Scoped composite connected.", connected.Status.ToString(), connected.ExtendedErrorCode?.HResult);
        var package = await FindExactAsync(connected.PackageCatalog, row.Catalog.Latest!.PackageId, ct, trace);
        var installed = package.InstalledVersion ?? throw new InvalidOperationException("No current installed match. Refresh first.");
        var mappedVersion=installed.Version;
        var installedPublisher=installed.GetMetadata(PackageVersionMetadataField.PublisherDisplayName);
        if (!MatchesInstalledId(installed, DesktopUpgrade.NativeCode(expected), expected.PackageFamilyName)
            || DesktopUpgrade.Applies(package.Id) && installed.PackageFamilyNames.Count != 0)
            throw new InvalidOperationException($"WinGet targets another installed copy ({mappedVersion}). Use the official page.");
        var nativeScope = NormalizeScope(installed.GetMetadata(PackageVersionMetadataField.InstalledScope));
        if (installed.Channel != expected.Channel || nativeScope != "unknown" && nativeScope != installedScope
            || installed.GetMetadata(PackageVersionMetadataField.InstallerType).ToLowerInvariant() != installedType)
            throw new InvalidOperationException("Installed metadata changed during review. Refresh first.");

        trace.Complete($"Installed-aware match={package.Id}; mapped version={mappedVersion}; channel={installed.Channel}; scope={nativeScope}");
        trace.Begin(AppUpdatePreparationStage.NativeApplicability, "Selecting the exact installed-aware default before any confirmation.");
        var priorProof = row.Catalog.NativeTargetProof;
        var initialAvailable = package.IsUpdateAvailable;
        var initialDefault = package.DefaultInstallVersion;
        var initialRelease = initialDefault is null ? null : new ReleaseMetadata(initialDefault.PackageCatalog.Info.Id,
            initialDefault.Id, initialDefault.Version, initialDefault.Channel, "unknown", "unknown", null);
        trace.Complete("Initial native availability/default tuple read.", available:initialAvailable, nativeDefault:initialRelease);
        var scanGreatest = priorProof?.CatalogGreatest ?? row.Catalog.Latest!;
        ReleaseMetadata release;
        if (priorProof is not null)
        {
            if (priorProof.SelectedTarget != row.Catalog.Latest || priorProof.InstalledIdentity != expected.Identity
                || priorProof.RawInstalledVersion != expected.InstalledVersion || priorProof.Scope != installedScope
                || !priorProof.NativeUpdateAvailable || priorProof.NativeRelation != VersionRelation.Greater
                || priorProof.CatalogGreatest.SourceId != row.Catalog.Latest!.SourceId
                || priorProof.CatalogGreatest.PackageId != row.Catalog.Latest.PackageId || priorProof.CatalogGreatest.Channel != row.Catalog.Latest.Channel)
                throw new InvalidOperationException("The prepared native target proof does not bind this installation.");
            release = row.Catalog.Latest!;
            NativeUpdatePolicy.RequirePinAwareTarget(release,initialAvailable,initialRelease,trace.Steps);
        }
        else
        {
            // Scan evidence only names the candidate to review. Fresh native evidence
            // must still agree before any manifest, confirmation or execution authority.
            var assessed = row.Catalog.InstalledCopy?.UpdateAssessment
                ?? throw new InvalidOperationException("Installed-aware scan evidence is missing. Refresh first.");
            if (assessed.MappedInstalledVersion != mappedVersion || assessed.Scope != installedScope)
                throw new InvalidOperationException("Installed-aware binding changed. Refresh first.");
            NativeUpdatePolicy.RequirePinAwareTarget(assessed.DefaultRelease!,initialAvailable,initialRelease,trace.Steps);
            if (!initialAvailable || initialRelease is null || initialRelease.SourceId != scanGreatest.SourceId
                || initialRelease.PackageId != scanGreatest.PackageId || initialRelease.Channel != scanGreatest.Channel)
                NativeUpdatePolicy.RequirePinAwareTarget(scanGreatest,initialAvailable,initialRelease,trace.Steps);
            release = initialRelease!;
        }
        trace.Begin(AppUpdatePreparationStage.ReviewedVersion, "Binding the exact native-selected version and known architecture.");
        var keys = CopyNative(package.AvailableVersions).Where(k => k.PackageCatalogId == ManifestResolver.PublicSourceId
            && k.Version == release.Version && k.Channel == release.Channel).ToList();
        if (keys.Count != 1) throw new InvalidOperationException("Reviewed catalog version is missing or ambiguous.");
        var key = keys[0];
        var version = package.GetPackageVersionInfo(key) ?? throw new InvalidOperationException("Version metadata is unavailable.");
        if (version.PackageCatalog.Info.Id != ManifestResolver.PublicSourceId || version.CompareToVersion(mappedVersion) != CompareResult.Greater)
            throw new InvalidOperationException("No newer version remains for this installation. Refresh first.");

        if(currentFacts.Architecture=="unknown" && expected.Architecture is not null)
        {
            var architecture=await ProveClassicArchitectureAsync(package,installed,expected.ProductCode,installedType,installedScope,ct);
            if(architecture is not null)currentFacts=currentFacts with{Architecture=architecture};
        }
        if(expected.Architecture is not null && expected.Architecture!=currentFacts.Architecture)
            throw new InvalidOperationException("Installed architecture changed. Refresh and review again.");

        trace.Complete($"Reviewed={key.PackageCatalogId}/{package.Id}/{key.Version}/{key.Channel}; comparison=Greater; architecture={currentFacts.Architecture}");
        trace.Begin(AppUpdatePreparationStage.ManifestBinding, "Binding installer manifest metadata and exact legal terms.");
        var desktop = DesktopUpgrade.Applies(release.PackageId) ? release.PackageId : null;
        var options = NativeUpdateOptions.Create(installedScope, desktop);
        options.PackageVersionId = key;
        var latestManifest=await PublicManifestClient.TryReadAsync(release,ct);
        var onlyWindowsInstaller = false;
        var manifestFingerprint = latestManifest is null ? null :
            AppUpdateGuards.NativeManifestFingerprint(release, latestManifest, out onlyWindowsInstaller);
        if(manifestFingerprint is null)
            throw new InvalidOperationException("Release metadata cannot be bound safely for native selection. Use the official page.");
#if STORE_PACKAGE
        // Recheck the reviewed variant at the point of use, including batch
        // and recovery paths. No Store action may require an elevated caller.
        var inspected = expected with { Scope = installedScope, InstallerType = installedType,
            Architecture = currentFacts.Architecture == "unknown" ? null : currentFacts.Architecture };
        if (NativeElevationPolicy.NeedsExternalUpdate(inspected, release, latestManifest!))
            throw new InvalidOperationException("This update needs administrator access. Use the publisher’s update instructions.");
#endif
        var reviewedNotepad = release.PackageId == "Notepad++.Notepad++" && installedScope == "machine"
            && installedType is "exe" or "nullsoft" && installed.Version == expected.InstalledVersion
            && AppUpdateGuards.IsReviewedNotepadUpgrade(expected, release,
                ReadDeclaredNotepadArchitecture(release.PackageId, expected.ProductCode, installedScope, installed.Version,
                    installed.GetMetadata(PackageVersionMetadataField.InstalledLocation)), latestManifest!);
        if (reviewedNotepad)
        {
            NativeUpdateOptions.SetNotepadMode(options, installedScope);
            DesktopUpgradeGuard.RequireReady(release.PackageId, expected, null);
            manifestFingerprint = "silent-notepad-x64-v1:" + manifestFingerprint;
        }
        PythonSetupProof? python = null;
        if (release.PackageId == PythonWinGetPolicy.Package && PythonWinGetPolicy.Current(expected) is not null)
        {
            python = PythonNativeMaintenance.Bind(expected, release, mappedVersion, latestManifest!, CopyNative(version.ProductCodes));
            NativeUpdateOptions.SetPythonMode(options, installedScope);
            manifestFingerprint = $"{PythonWinGetPolicy.Selection}:{python.Layout}:{python.Registration}:{manifestFingerprint}";
        }
        var selection = NativeInstallerAccess.Inspect(version, release, installedScope, options);
        var access = selection.Check.Access;
        var supportsMsiCodes = selection.SupportsMsiCodes(onlyWindowsInstaller);
        if (reviewedNotepad && access != InstallerAccess.SelfElevating)
            throw new InvalidOperationException("WinGet could not confirm this Notepad++ installer. Use the publisher’s update page.");
        var previousAccess = row.Catalog.InstalledCopy?.UpdateAssessment?.Access;
        if (previousAccess is not (null or InstallerAccess.Unconfirmed) && previousAccess != access)
            throw new InvalidOperationException("Installer requirements changed. Check for updates again.");
        var originalMsi = MsiUpgradeIdentityReader.Read(expected.ProductCode, installedScope);
        if (desktop is not null)
        {
            if (!AppUpdateGuards.ReviewedDesktopInstaller(release, latestManifest!))
                throw new InvalidOperationException("The desktop installer changed. Use the publisher’s update page.");
            DesktopUpgradeGuard.RequireReady(desktop, expected, originalMsi);
            manifestFingerprint = "silent-machine-x64-v1:" + manifestFingerprint;
        }
        var boundRelease = NativeUpdatePolicy.ForNativeSelection(release,installedScope) with { SourceUpdatedAt=source.Info.LastUpdateTime };
        // Check the original known facts before filling any previously unknown facts.
        if (!AppUpdateGuards.MatchesReviewedInstallation(row with { Catalog=row.Catalog with { Latest=boundRelease } }, currentFacts))
            throw new InvalidOperationException("Installed identity or metadata changed, or known architecture cannot be re-established. Refresh first.");
        var boundRow = row with {
            Installed = expected with { Scope=installedScope, Architecture=currentFacts.Architecture=="unknown"?null:currentFacts.Architecture, InstallerType=installedType },
            Catalog = row.Catalog with { Latest=boundRelease }
        };
        var manifestElevation = NativeElevationPolicy.RequiresAdministrator(boundRow.Installed, boundRelease, latestManifest!);
        if (!NativeElevationPolicy.ConsistentAccess(access, manifestElevation, UpdateDistribution.IsStore))
            throw new InvalidOperationException("This installer needs a separate update. Use the publisher’s update instructions.");
        var metadata = version.GetCatalogPackageMetadata();
        Uri.TryCreate(metadata.PackageUrl, UriKind.Absolute, out var selectedPage);
        boundRelease = boundRelease with { OfficialPage = OfficialPagePolicy.IsPageUri(selectedPage) ? selectedPage : null };
        boundRow = boundRow with { Catalog = boundRow.Catalog with { Latest = boundRelease } };
        var terms = CopyNative(metadata.Agreements).Select(x => new UpdateAgreement(x.Label, x.Text, x.Url)).ToArray();
        if (python is not null && (metadata.Publisher != PythonSetupPolicy.Publisher || terms.Length != 0
            || selection.Type != "burn" || access is not (InstallerAccess.Standard or InstallerAccess.SelfElevating)
            || manifestElevation || Elevation.WindowsProcessIdentity.IsElevated()))
            throw new InvalidOperationException("Couldn’t confirm the standard Python installer. Use the release page.");
        // SDK COM explicit-version upgrades bypass the CLI pin evaluator. Require
        // its separate, installed-aware pin result for this exact reviewed target.
        // DefaultInstallVersion alone is unsafe: it falls back when no update is allowed.
        trace.Complete($"Manifest fingerprint={manifestFingerprint}; package terms={terms.Length}");
        trace.Begin(AppUpdatePreparationStage.NativeApplicability, "Reading installed-aware availability and native default target.");
        var updateAvailable=package.IsUpdateAvailable;
        var nativeDefault=package.DefaultInstallVersion;
        var defaultRelease=nativeDefault is null?null:new ReleaseMetadata(nativeDefault.PackageCatalog.Info.Id,
            nativeDefault.Id,nativeDefault.Version,nativeDefault.Channel,"unknown","unknown",null);
        trace.Complete("Native availability/default tuple read.", available:updateAvailable, nativeDefault:defaultRelease);
        NativeUpdatePolicy.RequirePinAwareTarget(release,updateAvailable,defaultRelease,trace.Steps);
        ct.ThrowIfCancellationRequested();
        var selectionProof = new NativeUpdateTargetProof(scanGreatest,boundRelease,expected.Identity,local.Version,
            mappedVersion,installedScope,updateAvailable,VersionRelation.Greater,DateTimeOffset.UtcNow,boundRelease.SourceUpdatedAt!.Value);
        boundRow = boundRow with { Catalog = boundRow.Catalog with { NativeTargetProof = selectionProof,
            InstalledCopy = boundRow.Catalog.InstalledCopy is {} scanCopy && scanCopy.UpdateAssessment is {} scanAssessment
                ? scanCopy with { UpdateAssessment = scanAssessment with { InstalledFingerprint = UpdatePlanningRequest.Fingerprint(boundRow.Installed) } }
                : boundRow.Catalog.InstalledCopy } };
        trace.Begin(AppUpdatePreparationStage.ReviewIssued, "Issuing the bound native review; no update operation.");
        var review = new AppUpdateReview(boundRow, string.IsNullOrWhiteSpace(metadata.Publisher) ? "Publisher not supplied by catalog" : metadata.Publisher,
            sourceTerms, terms, false, DateTimeOffset.UtcNow) {
            SelectionMode=NativeSelectionMode.NativeInstalledAwareV1,
            RequiresAdministratorApproval=!UpdateDistribution.IsStore && manifestElevation,
            InstallerSignature = $"{key.PackageCatalogId}|native-installed-aware-v1|access:{access}|type:{selection.Type}|manifest:{manifestFingerprint}|installed:{currentFacts.Version}:{mappedVersion}:{currentFacts.Architecture}:{currentFacts.Scope}:{currentFacts.InstallerType}:{installedPublisher}"
        };
        var record = CreateAttemptRecord(review);
        if (!FileUpdateAttemptJournal.CanRecordNative(record.Request, record.Target, DateTimeOffset.UtcNow))
            throw new AppUpdatePreparationException(new(AppUpdatePreparationStage.Reconciliation,
                "Upracadabra can’t safely track this installation. No installer started.",
                "The reviewed installation or target cannot be recorded for verification.",
                UpdateErrorOrigin.ManagedPolicy, null, null, trace.Steps));
        trace.Complete($"Issued review={review.Fingerprint}; native-installed-aware-v1");
        return new(manager, package, key, options, review, originalMsi, connected.PackageCatalog, supportsMsiCodes,
            selection.SupportsRuntimeRestart(boundRow.Installed, boundRelease, latestManifest!), python);
    }
    public async Task<AppUpdateResult> ApplyAsync(AppUpdateReview review, IProgress<AppUpdateProgress> progress, CancellationToken ct)
    {
        if (UpdateDistribution.IsStore && (Elevation.WindowsProcessIdentity.IsElevated() || review.RequiresAdministratorApproval))
            throw new InvalidOperationException("Only normal user WinGet updates are allowed.");
        var guard=attempts??throw new InvalidOperationException("Durable update protection is not configured; no installer can start.");
        if(UpdaterDependencyPolicy.IsDependency(review.Row.Installed,review.Row.Catalog.Latest?.SourceId,review.Row.Catalog.Latest?.PackageId))
        {
            if(UpdaterDependencyPolicy.Bind(review.Row.Installed,review.Row.Catalog.Latest?.SourceId,review.Row.Catalog.Latest?.PackageId,review.Row.Catalog.Latest?.Version) is null)
                return new(false,"This App Installer target has no reviewed Windows identity mapping. No installer started.","NotStarted"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};
            if(dependencyFlow is null)throw new InvalidOperationException("The dependency worker is not configured. No installer started.");
            var dependencyRecord=CreateAttemptRecord(review);
            return await guard.ExecuteAsync(dependencyRecord.Request,dependencyRecord.Target,()=>dependencyFlow.ApplyAsync(review,progress,ct),ct);
        }
        Resolved resolved;
        try{await guard.EnsureCanPrepareAsync(review.Row.Installed,ct);resolved=await ResolveAsync(review.Row,review.SourceAgreements,ct);}
        catch(OperationCanceledException){return new(false,"Update canceled. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};}
        if (resolved.Review.SourceConsentRequired || resolved.Review.Fingerprint != review.Fingerprint)
            throw new InvalidOperationException("Target or terms changed. Review again.");
        var recorded=CreateAttemptRecord(resolved.Review);
        return await guard.ExecuteAsync(recorded.Request,recorded.Target,()=>NativeUpdateHandoff.ApplyAsync(resolved.Review,progress,ct,()=>ApplyResolvedAsync(resolved,review,progress,ct),elevationBatch),ct);
    }
#if !STORE_PACKAGE
    internal async Task<AppUpdateResult> ApplyFromAuthorizedHelperAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
    {
        if(review.SelectionMode!=NativeSelectionMode.NativeInstalledAwareV1||review.VendorReceipt is not null||!review.RequiresAdministratorApproval||!Elevation.WindowsProcessIdentity.IsElevated())
            return new(false,"This update was not approved for administrator execution.","NotStarted"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};
        Resolved resolved;
        try
        {
            ct.ThrowIfCancellationRequested();resolved=await ResolveAsync(review.Row,review.SourceAgreements,ct);ct.ThrowIfCancellationRequested();
            if(resolved.Review.SourceConsentRequired||resolved.Review.Fingerprint!=review.Fingerprint)
                return new(false,"The app, target or terms changed. Review this update again.","NotStarted"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};
        }
        catch(OperationCanceledException){return new(false,"Update canceled. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};}
        catch(Exception error){return new(false,"This update could not be prepared. No installer started.","NotStarted",error.HResult,PreparationFailure:AppUpdatePreparationFailure.FromException(error)){CompletionEvidence=UpdateCompletionEvidence.NoMutation};}
        return await ApplyResolvedAsync(resolved,review,progress,ct);
    }
#endif
    internal async Task<AppUpdateResult> ApplyFromDependencyWorkerAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
    {
        if(Elevation.WindowsProcessIdentity.IsElevated()||review.RequiresAdministratorApproval||review.SelectionMode!=NativeSelectionMode.NativeInstalledAwareV1
            ||review.VendorReceipt is not null||review.SourceConsentRequired||UpdaterDependencyPolicy.Bind(review.Row.Installed,review.Row.Catalog.Latest?.SourceId,review.Row.Catalog.Latest?.PackageId,review.Row.Catalog.Latest?.Version) is null)
            return new(false,"This review is not authorized for the dependency worker.","NotStarted"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};
        Resolved resolved;
        try{ct.ThrowIfCancellationRequested();resolved=await ResolveAsync(review.Row,review.SourceAgreements,ct);
            if(resolved.Review.Fingerprint!=review.Fingerprint||resolved.Review.SourceConsentRequired)throw new InvalidOperationException("Target or terms changed.");}
        catch(OperationCanceledException){return new(false,"Update canceled. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};}
        catch(Exception error){return new(false,"The dependency review changed or could not be prepared. No installer started.","NotStarted",error.HResult){CompletionEvidence=UpdateCompletionEvidence.NoMutation};}
        return await ApplyResolvedAsync(resolved,review,progress,ct,dependency:true);
    }
    // Shared by the real native handoff and its inert production-boundary diagnostic/tests.
    // Returning journal data never grants native execution or review authority.
    public static (UpdatePlanningRequest Request,UpdatePlanCandidate Target) CreateAttemptRecord(AppUpdateReview review)
    {
        if(review.SelectionMode!=NativeSelectionMode.NativeInstalledAwareV1)throw new InvalidOperationException("The native selection policy is unavailable.");
        var proof=review.Row.Catalog.NativeTargetProof??throw new InvalidOperationException("Native target proof is unavailable.");
        var app=review.Row.Installed;var release=review.Row.Catalog.Latest!;
        var goal=new UpdateProductGoal(release.PackageId,release.Version,release.Channel,ReleaseAuthority.CommunityCatalog){VersionKind=UpdateVersionKind.NativePackage};
        var request=new UpdatePlanningRequest(app,goal,new(UpdateOwnershipState.Unknown,UpdatePlanningRequest.Fingerprint(app),proof.ObservedAt));
        var target=new UpdatePlanCandidate("winget",request.SnapshotFingerprint,goal,release.SourceId,release.PackageId,
            release.Version,proof.MappedInstalledVersion,app.Scope,app.Architecture,proof.NativeRelation,UpdateExecutionAuthority.NativeInstalledBinding,proof.ObservedAt);
        return(request,target);
    }
    private static async Task<AppUpdateResult> ApplyResolvedAsync(Resolved resolved,AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct,bool dependency=false)
    {
        if(ct.IsCancellationRequested)return new(false,"Cancelled before start. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};
        try
        {
            DesktopUpgradeGuard.RequireReady(review.Row.Catalog.Latest!.PackageId, review.Row.Installed, resolved.OriginalMsi);
            if (resolved.Python is { } python && !PythonNativeMaintenance.Ready(python, review.Row.Installed))
                return new(false, PythonWinGetPolicy.BusyMessage, PythonWinGetPolicy.Busy)
                    { CompletionEvidence = UpdateCompletionEvidence.NoMutation };
            if (ct.IsCancellationRequested)
                return new(false, "Update canceled.", "Cancelled") { CompletionEvidence = UpdateCompletionEvidence.NoMutation };
            resolved.Options!.AcceptPackageAgreements=true;
            progress.Report(new(AppUpdatePhase.Queued));
        }
        catch(DesktopUpgradeBusyException busy){return new(false,busy.Message,"NotStarted"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};}
        catch(Exception error){return new(false,"The update could not start. No installer started.","NotStarted",error.HResult){CompletionEvidence=UpdateCompletionEvidence.NoMutation};}
        try { return await NativeUpdateOperationRunner.RunAsync(report=>
        {
            var operation=resolved.Manager.UpgradePackageAsync(resolved.Package!,resolved.Options);
            operation.Progress=(_,native)=>{var next=native.State switch{
                PackageInstallProgressState.Downloading=>AppUpdatePhase.Downloading,PackageInstallProgressState.Installing=>AppUpdatePhase.Installing,
                PackageInstallProgressState.PostInstall=>AppUpdatePhase.PostInstall,PackageInstallProgressState.Finished=>AppUpdatePhase.Finished,_=>AppUpdatePhase.Queued};
                report(AppUpdateProgress.FromFraction(next,next==AppUpdatePhase.Downloading?native.DownloadProgress:native.InstallationProgress));};
            return new(ConvertOutcomeAsync(operation.AsTask(), resolved.SupportsRuntimeRestart),()=>{var observer=resolved.Manager.GetInstallProgress(resolved.Package!,resolved.Manager.GetPredefinedPackageCatalog(PredefinedPackageCatalog.OpenWindowsCatalog).Info);return observer is null?null:ConvertOutcomeAsync(observer.AsTask(), resolved.SupportsRuntimeRestart);},()=>operation.Cancel());
        },result =>
        {
            progress.Report(new(AppUpdatePhase.PostInstall));
            return NativeUpdateVerification.CheckRegistrationAsync(result,
                () => VerifyResolvedAsync(resolved, review, result), ct);
        },progress,ct,deferVerification:dependency); }
        finally { GC.KeepAlive(resolved.Catalog); }
    }
    private static async Task<NativeInstallOutcome> ConvertOutcomeAsync(Task<InstallResult> task, bool runtimeRestart)
    {
        var result = await task;
        return NativeUpdateVerification.WithRuntimeRestart(new(result.Status.ToString(), result.ExtendedErrorCode?.HResult,
            result.InstallerErrorCode, result.RebootRequired), runtimeRestart);
    }
    private static async Task<AppUpdateResult> VerifyResolvedAsync(Resolved resolved,AppUpdateReview review,NativeInstallOutcome result)
    {
        using var nativeRead = Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.Enter();
        if (resolved.Python is { } python)
            return await PythonNativeMaintenance.VerifyAsync(review.Row, python, result,
                token => PythonSetupInstaller.ObserveAsync(python, token));
        var verified = false;
        AppUpdatePreparationFailure? verificationFailure = null;
        FreshInstalledUpdateFacts? observedFacts=null;
        MsiReplacement? replacement=null;
        var observedRelation=VersionRelation.Unknown;
        PackageCatalog? verificationCatalog=null;
        try
        {
            var manager=new PackageManager();
            var source = manager.GetPredefinedPackageCatalog(PredefinedPackageCatalog.OpenWindowsCatalog);
            if (source.Info.Id != ManifestResolver.PublicSourceId || source.Info.Origin != PackageCatalogOrigin.Predefined) throw new InvalidOperationException();
            var currentTerms = CopyNative(source.SourceAgreements).Select(x => new UpdateAgreement(x.Label,x.Text,x.Url)).ToArray();
            if (!AppUpdateGuards.CanAcceptReviewedSource(review.SourceAgreements,currentTerms)) throw new InvalidOperationException("Source terms changed.");
            source.AcceptSourceAgreements = true; // Exact already-confirmed terms only.
            source.PackageCatalogBackgroundUpdateInterval = TimeSpan.Zero;
            var options = new CreateCompositePackageCatalogOptions { CompositeSearchBehavior = CompositeSearchBehavior.RemotePackagesFromAllCatalogs, InstalledScope = StrictScope(review.Row.Installed.Scope!) };
            options.Catalogs.Add(source);
            var connection = await manager.CreateCompositePackageCatalog(options).ConnectAsync().AsTask();
            if (connection.Status == ConnectResultStatus.Ok)
            {
                verificationCatalog=connection.PackageCatalog;
                var current = await FindExactAsync(connection.PackageCatalog,review.Row.Catalog.Latest!.PackageId,CancellationToken.None);
                // Prefer the exact original registration. A changed MSI ProductCode must
                // independently prove a unique replacement in the captured upgrade family.
                if (current.InstalledVersion is { } installed && MatchesInstalledId(installed,DesktopUpgrade.NativeCode(review.Row.Installed),review.Row.Installed.PackageFamilyName))
                {
                    var local=await FindLocalInstallationAsync(manager,review.Row,CancellationToken.None);
                    var installedType=local.InstallerType.ToLowerInvariant();
                    var installedScope=NormalizeScope(local.Scope);
                    var architecture="unknown";
                    if(installedType=="msix")
                    {
                        var msix=ReadCurrentUserMsix(review.Row.Installed.PackageFamilyName,CancellationToken.None);
                        if(msix.Version!=local.Version)throw new InvalidOperationException("Current-user package facts disagree.");
                        installedScope="user";architecture=msix.Architecture;
                    }
                    else if(review.Row.Installed.Architecture is not null)
                        architecture=await ProveClassicArchitectureAsync(current,installed,review.Row.Installed.ProductCode,installedType,installedScope,CancellationToken.None)??"unknown";
                    var correlatedScope=NormalizeScope(installed.GetMetadata(PackageVersionMetadataField.InstalledScope));
                    var facts=new FreshInstalledUpdateFacts(local.Version,local.Channel,installedScope,architecture,installedType,
                        installed.Channel==local.Channel && (correlatedScope=="unknown" || correlatedScope==installedScope)
                        && installed.GetMetadata(PackageVersionMetadataField.InstallerType).ToLowerInvariant()==installedType);
                    var relation=installed.CompareToVersion(review.Row.Catalog.Latest!.Version) switch {
                        CompareResult.Equal=>VersionRelation.Equal,CompareResult.Greater=>VersionRelation.Greater,
                        CompareResult.Lesser=>VersionRelation.Less,_=>VersionRelation.Unknown
                    };
                    observedFacts=facts;observedRelation=relation;
                    verified=NativeUpdatePolicy.VerifyUpdatedInstallation(review.Row,facts,relation);
                }
                else if(current.InstalledVersion is { } successor && resolved.OriginalMsi is {} before && CopyNative(successor.ProductCodes) is {Count:1} codes)
                {
                    var code=codes[0];var scope=NormalizeScope(successor.GetMetadata(PackageVersionMetadataField.InstalledScope));
                    var successorRow=review.Row with{Installed=review.Row.Installed with{ProductCode=code,PackageFamilyName=null}};
                    var local=await FindLocalInstallationAsync(manager,successorRow,CancellationToken.None);
                    var identity=MsiUpgradeIdentityReader.Read(code,scope);
                    var facts=new FreshInstalledUpdateFacts(local.Version,local.Channel,scope,identity?.Architecture??"unknown",local.InstallerType.ToLowerInvariant(),
                        MatchesInstalledId(successor,code,null)&&successor.Channel==local.Channel
                        &&successor.GetMetadata(PackageVersionMetadataField.InstallerType).Equals(local.InstallerType,StringComparison.OrdinalIgnoreCase));
                    static VersionRelation Relation(CompareResult result)=>result switch{CompareResult.Equal=>VersionRelation.Equal,CompareResult.Greater=>VersionRelation.Greater,CompareResult.Lesser=>VersionRelation.Less,_=>VersionRelation.Unknown};
                    var oldPresent=MsiUpgradeIdentityReader.RegistrationPresentOrUnknown(before.ProductCode,before.Scope)||await LocalProductPresentOrUnknownAsync(manager,before.ProductCode);
                    replacement=new(before,new(source.Info.Id,current.Id,code,facts,identity,1,
                        MsiUpgradeIdentityReader.RelatedInstalledCount(before.UpgradeCode),oldPresent,false,
                        Relation(successor.CompareToVersion(review.Row.Catalog.Latest!.Version)),
                        Relation(successor.CompareToVersion(review.Row.Catalog.NativeTargetProof?.MappedInstalledVersion??before.Version))));
                    verified=NativeSuccessorPolicy.Verify(review.Row,before,replacement.After);
                }
            }
        }
        catch (Exception error) { verificationFailure = AppUpdatePreparationFailure.FromException(error, AppUpdatePreparationStage.PostVerification); }
        finally { GC.KeepAlive(verificationCatalog); }
        return NativeUpdateVerification.Complete(review.Row, result, verified, observedFacts, observedRelation,
            verificationFailure, resolved.SupportsMsiCodes, replacement);
    }

    private static async Task<string?> ProveClassicArchitectureAsync(CatalogPackage package,PackageVersionInfo installed,string? productCode,string installedType,string scope,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(ReadMsiArchitecture(productCode,scope) is { } msi)return msi;
        if(ReadDeclaredNotepadArchitecture(package.Id,productCode,scope,installed.Version,installed.GetMetadata(PackageVersionMetadataField.InstalledLocation)) is { } pe)return pe;
        if(string.IsNullOrWhiteSpace(productCode))return null;
        var keys=CopyNative(package.AvailableVersions).Where(key=>key.PackageCatalogId==ManifestResolver.PublicSourceId && key.Channel==installed.Channel)
            .Where(key=>package.GetPackageVersionInfo(key) is { } info && info.CompareToVersion(installed.Version)==CompareResult.Equal
                && CopyNative(info.ProductCodes).Contains(productCode,StringComparer.OrdinalIgnoreCase)).ToArray();
        if(keys.Length!=1)return null;
        var canonical=package.GetPackageVersionInfo(keys[0]);
        if(canonical is null || !CopyNative(canonical.ProductCodes).Contains(productCode,StringComparer.OrdinalIgnoreCase))return null;
        var release=new ReleaseMetadata(ManifestResolver.PublicSourceId,package.Id,keys[0].Version,installed.Channel,"unknown",installedType,null);
        var manifest=await PublicManifestClient.TryReadAsync(release,ct);
        return manifest is null?null:AppUpdateGuards.FindInstalledArchitecture(release,productCode,installedType,scope,manifest);
    }
    private static string? ReadDeclaredNotepadArchitecture(string packageId,string? productCode,string scope,string version,string nativeLocation)
    {
        // A bounded product-specific primary-binary declaration. Never infer an
        // app's architecture from a generic icon, uninstaller, launcher or name.
        if(packageId!="Notepad++.Notepad++" || !string.Equals(productCode,"Notepad++",StringComparison.OrdinalIgnoreCase) || scope is not ("user" or "machine"))return null;
        var proofs=new List<(string Path,string Architecture)>();
        foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
        {
            try
            {
                using var root=RegistryKey.OpenBaseKey(scope=="machine"?RegistryHive.LocalMachine:RegistryHive.CurrentUser,view);
                using var key=root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\"+productCode,writable:false);
                if(key is null)continue;
                string Text(string field)=>key.GetValue(field,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string??"";
                if(Text("DisplayVersion")!=version)continue;
                var icon=Text("DisplayIcon");
                icon=System.Text.RegularExpressions.Regex.Replace(icon.Trim(),@",\s*-?\d+$","").Trim('"');
                if(!Path.IsPathFullyQualified(icon) || icon.StartsWith(@"\\",StringComparison.Ordinal)
                    || !Path.GetFileName(icon).Equals("notepad++.exe",StringComparison.OrdinalIgnoreCase))continue;
                var path=Path.GetFullPath(icon);
                var locationMatches=true;
                foreach(var location in new[]{Text("InstallLocation"),nativeLocation}.Where(value=>!string.IsNullOrWhiteSpace(value)))
                {
                    if(!Path.IsPathFullyQualified(location) || location.StartsWith(@"\\",StringComparison.Ordinal)){locationMatches=false;break;}
                    var directory=Path.GetFullPath(location).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
                    if(!path.StartsWith(directory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)){locationMatches=false;break;}
                }
                if(!locationMatches)continue;
                var reparse=false;for(var ancestor=new FileInfo(path) as FileSystemInfo;ancestor is not null;ancestor=ancestor is FileInfo file?file.Directory:((DirectoryInfo)ancestor).Parent)
                    if((ancestor.Attributes&FileAttributes.ReparsePoint)!=0){reparse=true;break;}
                if(reparse)continue;
                using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                var info=FileVersionInfo.GetVersionInfo(path);
                if(info.ProductName!="Notepad++" || info.ProductVersion!=version || !string.Equals(info.OriginalFilename,"notepad++.exe",StringComparison.OrdinalIgnoreCase))continue;
                var header=new byte[4096];var read=stream.Read(header);
                if(AppUpdateGuards.ReadPeArchitecture(header.AsSpan(0,read)) is { } architecture)proofs.Add((path,architecture));
            }
            catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException){/* A missing exact proof stays unresolved. */}
        }
        var distinct=proofs.Distinct().ToArray();return distinct.Length==1?distinct[0].Architecture:null;
    }
    private static string? ReadMsiArchitecture(string? productCode,string scope)
    {
        if(!Guid.TryParse(productCode,out var product))return null;
        var code=product.ToString("B").ToUpperInvariant();var architectures=new List<string>();
        foreach(var context in scope=="machine"?new uint[]{4}:scope=="user"?new uint[]{1,2}:[])
        {
            var cache=new StringBuilder(32768);uint length=(uint)cache.Capacity;
            if(MsiGetProductInfoEx(code,null,context,"LocalPackage",cache,ref length)!=0 || cache.Length==0
                || !Path.IsPathFullyQualified(cache.ToString()) || cache.ToString().StartsWith(@"\\",StringComparison.Ordinal))continue;
            uint database=0,view=0,record=0,summary=0;
            try
            {
                // MSI database and summary are opened read-only; no install, repair,
                // configuration, query-Win32_Product or write operation occurs.
                if(MsiOpenDatabase(cache.ToString(),IntPtr.Zero,out database)!=0)continue;
                if(MsiDatabaseOpenView(database,"SELECT `Value` FROM `Property` WHERE `Property` = 'ProductCode'",out view)!=0
                    || MsiViewExecute(view,0)!=0 || MsiViewFetch(view,out record)!=0)continue;
                var cachedCode=new StringBuilder(100);uint codeLength=(uint)cachedCode.Capacity;
                if(MsiRecordGetString(record,1,cachedCode,ref codeLength)!=0 || !cachedCode.ToString().Equals(code,StringComparison.OrdinalIgnoreCase))continue;
                if(MsiGetSummaryInformation(database,null,0,out summary)!=0)continue;
                var template=new StringBuilder(2048);uint templateLength=(uint)template.Capacity;
                if(MsiSummaryInfoGetProperty(summary,7,out _,out _,out _,template,ref templateLength)!=0)continue;
                if(AppUpdateGuards.ParseMsiArchitecture(template.ToString()) is { } architecture)architectures.Add(architecture);
            }
            finally
            {
                if(summary!=0)MsiCloseHandle(summary);if(record!=0)MsiCloseHandle(record);if(view!=0)MsiCloseHandle(view);if(database!=0)MsiCloseHandle(database);
            }
        }
        var unique=architectures.Distinct(StringComparer.Ordinal).ToArray();return unique.Length==1?unique[0]:null;
    }
    [DllImport("msi.dll",CharSet=CharSet.Unicode,EntryPoint="MsiGetProductInfoExW")]private static extern uint MsiGetProductInfoEx(string productCode,string? userSid,uint context,string property,StringBuilder value,ref uint size);
    [DllImport("msi.dll",CharSet=CharSet.Unicode,EntryPoint="MsiOpenDatabaseW")]private static extern uint MsiOpenDatabase(string path,IntPtr persist,out uint database);
    [DllImport("msi.dll",CharSet=CharSet.Unicode,EntryPoint="MsiDatabaseOpenViewW")]private static extern uint MsiDatabaseOpenView(uint database,string query,out uint view);
    [DllImport("msi.dll")]private static extern uint MsiViewExecute(uint view,uint record);
    [DllImport("msi.dll")]private static extern uint MsiViewFetch(uint view,out uint record);
    [DllImport("msi.dll",CharSet=CharSet.Unicode,EntryPoint="MsiRecordGetStringW")]private static extern uint MsiRecordGetString(uint record,uint field,StringBuilder value,ref uint size);
    [DllImport("msi.dll",CharSet=CharSet.Unicode,EntryPoint="MsiGetSummaryInformationW")]private static extern uint MsiGetSummaryInformation(uint database,string? path,uint updateCount,out uint summary);
    [DllImport("msi.dll",CharSet=CharSet.Unicode,EntryPoint="MsiSummaryInfoGetPropertyW")]private static extern uint MsiSummaryInfoGetProperty(uint summary,uint property,out uint dataType,out int integerValue,out System.Runtime.InteropServices.ComTypes.FILETIME fileTime,StringBuilder value,ref uint size);
    [DllImport("msi.dll")]private static extern uint MsiCloseHandle(uint handle);

    private static async Task<bool> LocalProductPresentOrUnknownAsync(PackageManager manager,string productCode)
    {
        var reference=manager.GetLocalPackageCatalog(LocalPackageCatalog.InstalledPackages);reference.AcceptSourceAgreements=false;
        var connection=await reference.ConnectAsync().AsTask();if(connection.Status!=ConnectResultStatus.Ok)return true;
        var options=new FindPackagesOptions{ResultLimit=2};options.Filters.Add(new PackageMatchFilter{Field=PackageMatchField.ProductCode,Option=PackageFieldMatchOption.EqualsCaseInsensitive,Value=productCode});
        var found=await connection.PackageCatalog.FindPackagesAsync(options).AsTask();
        return found.Status!=FindPackagesResultStatus.Ok||found.WasLimitExceeded||found.Matches.Count!=0;
    }
    private static async Task<LocalInstalledSnapshot> FindLocalInstallationAsync(PackageManager manager, AppRow row, CancellationToken ct, PreparationTrace? trace = null)
    {
        var reference = manager.GetLocalPackageCatalog(LocalPackageCatalog.InstalledPackages);
        reference.AcceptSourceAgreements = false;
        var connection = await reference.ConnectAsync().AsTask(); ct.ThrowIfCancellationRequested();
        trace?.Complete("Local catalog connected.", connection.Status.ToString(), connection.ExtendedErrorCode?.HResult);
        if (connection.Status != ConnectResultStatus.Ok)
            throw trace is null ? new InvalidOperationException("Local installed inventory is unavailable.") : trace.NativeFailure("Local installed inventory is unavailable.", connection.Status.ToString(), connection.ExtendedErrorCode?.HResult);
        var search = new FindPackagesOptions { ResultLimit = 2 };
        var nativeCode = DesktopUpgrade.NativeCode(row.Installed);
        if (!string.IsNullOrWhiteSpace(nativeCode)) search.Filters.Add(new PackageMatchFilter { Field = PackageMatchField.ProductCode,Option = PackageFieldMatchOption.EqualsCaseInsensitive,Value = nativeCode });
        if (!string.IsNullOrWhiteSpace(row.Installed.PackageFamilyName)) search.Filters.Add(new PackageMatchFilter { Field = PackageMatchField.PackageFamilyName,Option = PackageFieldMatchOption.EqualsCaseInsensitive,Value = row.Installed.PackageFamilyName });
        var result = await connection.PackageCatalog.FindPackagesAsync(search).AsTask(); ct.ThrowIfCancellationRequested();
        trace?.Complete($"Local matches={result.Matches.Count}; truncated={result.WasLimitExceeded}", result.Status.ToString());
        if (result.Status != FindPackagesResultStatus.Ok || result.WasLimitExceeded || result.Matches.Count != 1)
            throw new InvalidOperationException("Exact local installation is missing or ambiguous. Refresh first.");
        try
        {
            var installed = result.Matches[0].CatalogPackage.InstalledVersion;
            if (installed is null || !MatchesInstalledId(installed,nativeCode,row.Installed.PackageFamilyName))
                throw new InvalidOperationException("Exact local installation changed. Refresh first.");
            if (DesktopUpgrade.Applies(row.Catalog.Latest?.PackageId) &&
                (installed.PackageFamilyNames.Count != 0 || !result.Matches[0].CatalogPackage.Id.Equals(
                    $@"ARP\Machine\X64\{nativeCode}", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("The desktop registration changed. Refresh first.");
            // WinGet versions hold weak source references. No native version escapes this
            // owner scope: copy facts while its catalog/search result are still alive.
            return new(installed.Id,installed.Version,installed.Channel,
                installed.GetMetadata(PackageVersionMetadataField.InstallerType),
                installed.GetMetadata(PackageVersionMetadataField.InstalledScope));
        }
        finally { GC.KeepAlive(result); GC.KeepAlive(connection); }
    }
    private static MsixFacts ReadCurrentUserMsix(string? family, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(family)) throw new InvalidOperationException("Current-user package family is missing.");
        var facts = new List<MsixFacts>();
        foreach (var package in new global::Windows.Management.Deployment.PackageManager().FindPackagesForUser(""))
        {
            ct.ThrowIfCancellationRequested();
            if (package.IsFramework || package.IsResourcePackage || !package.Id.FamilyName.Equals(family,StringComparison.OrdinalIgnoreCase)) continue;
            var version = package.Id.Version;
            facts.Add(new($"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}",package.Id.Architecture.ToString().ToLowerInvariant()));
        }
        return facts.Count == 1 ? facts[0] : throw new InvalidOperationException("Exact current-user package is missing or ambiguous. Use the official page.");
    }
    private static PackageInstallScope StrictScope(string scope) => scope switch { "user" => PackageInstallScope.User,"machine" => PackageInstallScope.System,_ => throw new InvalidOperationException("Installed scope is missing.") };
    private static string NormalizeScope(string scope) => scope.ToLowerInvariant() switch { "user" => "user","system" or "machine" => "machine",_ => "unknown" };
    private static bool MatchesInstalledId(PackageVersionInfo info,string? code,string? family)
        => AppUpdateGuards.MatchesInstalledIdentifiers(code,family,CopyNative(info.ProductCodes),CopyNative(info.PackageFamilyNames));
    private static List<T> CopyNative<T>(IReadOnlyList<T> view)
    {
        var copy = new List<T>(view.Count); for (var i = 0;i < view.Count;i++) copy.Add(view[i]); return copy;
    }
    private static async Task<CatalogPackage> FindExactAsync(PackageCatalog catalog,string id,CancellationToken ct,PreparationTrace? trace = null)
    {
        var options = new FindPackagesOptions { ResultLimit = 2 };
        options.Filters.Add(new PackageMatchFilter { Field = PackageMatchField.Id,Option = PackageFieldMatchOption.Equals,Value = id });
        var result = await catalog.FindPackagesAsync(options).AsTask(); ct.ThrowIfCancellationRequested();
        trace?.Complete($"Exact package matches={result.Matches.Count}; truncated={result.WasLimitExceeded}", result.Status.ToString());
        if (result.Status != FindPackagesResultStatus.Ok || result.WasLimitExceeded || result.Matches.Count != 1 || result.Matches[0].CatalogPackage.Id != id)
            throw new InvalidOperationException("Exact installed/catalog match is missing or ambiguous. Refresh first.");
        return result.Matches[0].CatalogPackage;
    }

    private sealed class PreparationTrace(Action<AppUpdatePreparationStep>? observer)
    {
        private readonly List<AppUpdatePreparationStep> steps = [];
        public AppUpdatePreparationStage Stage { get; private set; } = AppUpdatePreparationStage.Eligibility;
        public IReadOnlyList<AppUpdatePreparationStep> Steps => Array.AsReadOnly(steps.ToArray());
        public void Begin(AppUpdatePreparationStage stage, string detail)
        { Stage = stage; Add(new(stage, DateTimeOffset.UtcNow, detail)); }
        public void Complete(string detail, string? status = null, int? hr = null, bool? available = null, ReleaseMetadata? nativeDefault = null)
            => Add(new(Stage, DateTimeOffset.UtcNow, detail, true, status, hr, available, nativeDefault));
        private void Add(AppUpdatePreparationStep step) { steps.Add(step); observer?.Invoke(step); }
        public AppUpdatePreparationException NativeFailure(string message, string status, int? hr)
            => new(new(Stage, message, $"Native status={status}; HRESULT={(hr is null ? "not supplied" : $"0x{hr:X8}")}",
                UpdateErrorOrigin.Native, hr, null, Steps));
    }
}
