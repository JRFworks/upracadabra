using System.Runtime.CompilerServices;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
namespace Upracadabra.Core.AppUpdates;
public interface IFirefoxVendorEnvironment
{
    Task<FirefoxInstallationProof> ReadAsync(InstalledApp app,CancellationToken ct);
    void RequireClosed(string root);
    Task<AppUpdateResult> ExecuteAsync(AppUpdateReview review,FirefoxVendorMetadata metadata,IProgress<AppUpdateProgress> progress,CancellationToken ct);
}
public sealed class FirefoxVendorBackend(IFirefoxVendorEnvironment environment,FirefoxVendorMetadata metadata,UpdateAttemptCoordinator? attempts=null,
    Func<IReadOnlyList<AppUpdateReview>,ElevationBatchSession>? createElevationBatch=null):IAppUpdateBackend,IConfirmedUpdateBatchBackend,IDependencyBatchBoundary,IMaterialEffectsGrantIssuer
{
    private readonly ConditionalWeakTable<AppUpdateReview,string> issued=new();
    private ElevationBatchSession? batch;
    private readonly Dictionary<string,FirefoxVendorReceipt> receipts = new(StringComparer.Ordinal);
    public async Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? accepted,CancellationToken ct)
    {
        if(accepted is {Count:>0}||row.Catalog.VendorTarget is not {} target||!target.Binds(row.Installed,DateTimeOffset.UtcNow)||row.Catalog.IdentityConflict)throw new InvalidOperationException("No proven fresh Mozilla release target.");
        var proof=await environment.ReadAsync(row.Installed,ct);
        if(proof!=row.Installed.FirefoxInstallation)throw new InvalidOperationException("Firefox installation or settings changed. Refresh first.");
        environment.RequireClosed(proof.Root);
        var receipt=await metadata.PrepareAsync(target,proof,ct);
        var receiptKey=FirefoxVendorPolicy.Fingerprint(target);
        if(receipts.TryGetValue(receiptKey,out var previous)&&previous.Valid(row.Installed,DateTimeOffset.UtcNow)
            &&receipt with{CheckedAt=previous.CheckedAt}==previous)receipt=previous;
        if(receipts.Count>=128&&!receipts.ContainsKey(receiptKey))receipts.Clear();
        receipts[receiptKey]=receipt;
        var review=new AppUpdateReview(row,"Mozilla Corporation",[],[],false,DateTimeOffset.UtcNow)
        {SelectionMode=NativeSelectionMode.FirefoxVendorReleaseV1,RequiresAdministratorApproval=true,VendorReceipt=receipt,MaterialEffects=FirefoxPrivacyPolicy.Effects(proof),InstallerSignature=FirefoxVendorPolicy.Fingerprint(receipt)};
        RequirePreparedReview(review);issued.Add(review,review.Fingerprint);return review;
    }
    public AppUpdateReview AuthorizeEffects(AppUpdateReview fresh, MaterialEffectsGrant grant)
    {
        if (!issued.TryGetValue(fresh,out var fingerprint) || fingerprint != fresh.Fingerprint || fresh.MaterialConsent is not null)
            throw new InvalidOperationException("This adapter did not issue the unchanged privacy review.");
        var authorized = fresh with { MaterialConsent = grant }; RequireReview(authorized);
        issued.Remove(fresh); issued.Add(authorized,authorized.Fingerprint); return authorized;
    }
    public async Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
    {
        if(!issued.TryGetValue(review,out var fingerprint)||fingerprint!=review.Fingerprint)throw new InvalidOperationException("This adapter did not issue the unchanged review.");
        issued.Remove(review);
        var guard=attempts??throw new InvalidOperationException("Durable vendor update protection is unavailable.");
        try{await guard.EnsureCanPrepareAsync(review.Row.Installed,ct);await RevalidateAsync(review,ct);}
        catch(OperationCanceledException){return NoMutation("Update canceled. No installer started.","Cancelled");}
        var recorded=CreateAttemptRecord(review);
        return await guard.ExecuteAsync(recorded.Request,recorded.Target,()=>NativeUpdateHandoff.ApplyAsync(review,progress,ct,
            ()=>throw new InvalidOperationException("The protected Firefox update requires its authenticated elevated helper."),batch),ct);
    }
    // Called only after the host authenticates the parent and claims its sealed, unique batch member.
    public async Task<AppUpdateResult> ApplyAuthorizedAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
    {
        try{await RevalidateAsync(review,ct);ct.ThrowIfCancellationRequested();}
        catch(OperationCanceledException){return NoMutation("Update canceled. No installer started.","Cancelled");}
        catch(Exception error){return NoMutation("Firefox or its target changed. Review again. No installer started.","NotStarted") with {HResult=error.HResult};}
        return await environment.ExecuteAsync(review,metadata,progress,ct);
    }
    private async Task RevalidateAsync(AppUpdateReview review,CancellationToken ct)
    {
        RequireReview(review);
        var proof=await environment.ReadAsync(review.Row.Installed,ct);
        if(proof!=review.Row.Installed.FirefoxInstallation)throw new InvalidOperationException("Original Firefox proof changed.");
        environment.RequireClosed(proof.Root);
        var current=await metadata.PrepareAsync(review.VendorReceipt!.Target,proof,ct);
        if(current with{CheckedAt=review.VendorReceipt.CheckedAt}!=review.VendorReceipt)throw new InvalidOperationException("Mozilla target or recipe changed.");
    }
    public static void RequireReview(AppUpdateReview review)
    { RequirePreparedReview(review); MaterialEffectsPolicy.RequireGrant(review); }
    public static void RequirePreparedReview(AppUpdateReview review)
    {
        if(review.SelectionMode!=NativeSelectionMode.FirefoxVendorReleaseV1||!review.RequiresAdministratorApproval||review.SourceConsentRequired
            ||review.SourceAgreements.Count!=0||review.PackageAgreements.Count!=0||review.Publisher!="Mozilla Corporation"||review.VendorReceipt is not {} receipt
            ||review.Row.Catalog.VendorTarget!=receipt.Target||!receipt.Valid(review.Row.Installed,DateTimeOffset.UtcNow)
            ||review.MaterialEffects!=FirefoxPrivacyPolicy.Effects(review.Row.Installed.FirefoxInstallation!)
            ||review.InstallerSignature!=FirefoxVendorPolicy.Fingerprint(receipt))throw new InvalidOperationException("Unreviewed Mozilla execution authority.");
    }
    public static (UpdatePlanningRequest Request,UpdatePlanCandidate Target) CreateAttemptRecord(AppUpdateReview review)
    {
        RequireReview(review);var app=review.Row.Installed;var receipt=review.VendorReceipt!;
        var goal=new UpdateProductGoal(FirefoxVendorPolicy.Package,receipt.Target.Version,"release",ReleaseAuthority.OfficialVendor);
        var request=new UpdatePlanningRequest(app,goal,new(UpdateOwnershipState.NoSupportedManager,UpdatePlanningRequest.Fingerprint(app),receipt.CheckedAt));
        var target=new UpdatePlanCandidate(FirefoxVendorPolicy.Adapter,request.SnapshotFingerprint,goal,FirefoxVendorPolicy.Source,FirefoxVendorPolicy.Package,goal.Version,app.InstalledVersion!,app.Scope,app.Architecture,VersionRelation.Greater,UpdateExecutionAuthority.VendorSameInstallation,receipt.CheckedAt){VendorReceipt=receipt};
        return(request,target);
    }
    public IAsyncDisposable BeginConfirmedBatch(IReadOnlyList<AppUpdateReview> reviews)
    {
        if(createElevationBatch is null)throw new InvalidOperationException("Vendor elevation is not configured.");
        if(batch is not null)throw new InvalidOperationException("A vendor batch is active.");
        foreach(var review in reviews)RequireReview(review);
        var session=createElevationBatch(reviews);batch=session;return new Lease(this,session);
    }
    public async Task DrainDependencyWorkersAsync(){if(batch is not null)await batch.DisposeAsync();}
    private sealed class Lease(FirefoxVendorBackend owner,ElevationBatchSession session):IAsyncDisposable
    {public async ValueTask DisposeAsync(){try{await session.DisposeAsync();}finally{if(ReferenceEquals(owner.batch,session))owner.batch=null;}}}
    private static AppUpdateResult NoMutation(string message,string status)=>new(false,message,status){CompletionEvidence=UpdateCompletionEvidence.NoMutation};
}
public static class FirefoxSuccessorPolicy
{
    public static bool Verify(AppUpdateReview review,InventorySnapshot inventory,InstalledApp successor,FirefoxInstallationProof proof)
    {
        var original=review.Row.Installed.FirefoxInstallation;var target=review.VendorReceipt?.Target;
        if(original is null||target is null||!inventory.Complete||!proof.Binds(successor)||successor.InstalledVersion!=target.Version
            ||proof.Root!=original.Root||proof.DirectoryIdentity!=original.DirectoryIdentity||proof.Architecture!=original.Architecture||proof.Locale!=original.Locale
            ||proof.SettingsFingerprint!=original.SettingsFingerprint||proof.CustomFilesFingerprint!=original.CustomFilesFingerprint
            ||proof.AgentId!=original.AgentId||proof.RegisterDefaultAgent!=original.RegisterDefaultAgent
            ||proof.LauncherTelemetry is not { IsBounded:true, Registry64:FirefoxLauncherTelemetryState.Enabled }
            ||original.RegisterDefaultAgent==0&&proof.AgentTaskFingerprint!=original.AgentTaskFingerprint)return false;
        var sameRoot=inventory.Apps.Where(x=>x.IdentityEvidence.Any(w=>w.PayloadRoot?.TrimEnd('\\').Equals(original.Root,StringComparison.OrdinalIgnoreCase)==true)).ToArray();
        return sameRoot.Length==1&&sameRoot[0]==successor&&successor.IdentityEvidence.Count(w=>w.Kind=="registry")==1
            &&!inventory.Apps.Any(x=>x.InstalledVersion==review.Row.Installed.InstalledVersion&&x.IdentityEvidence.Any(w=>review.Row.Installed.IdentityEvidence.Any(old=>old.Kind=="registry"&&w.Kind==old.Kind&&w.Key==old.Key&&w.Scope==old.Scope&&w.View==old.View)));
    }
}
