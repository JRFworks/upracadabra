using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
namespace Upracadabra.Core.AppUpdates;
public sealed record BatchReviewItem(AppRow Row,AppUpdateReview? Review,string? BlockedReason)
{
    public AppUpdatePreparationFailure? PreparationFailure { get; init; }
    public bool PreparationCancelled { get; init; } // Explicit coordinator fact, never inferred from diagnostic text.
    public string Key=>Upracadabra.Core.Inventory.InstalledInstanceKey.For(Row.Installed);
    public bool Ready=>!PreparationCancelled && BlockedReason is null && Review is {SourceConsentRequired:false};
}
public sealed record BatchUpdatePreparation(IReadOnlyList<BatchReviewItem> Items,DateTimeOffset CreatedAt,bool Cancelled=false)
{
    public BatchQueueConfirmation CreateConfirmation() => new(Fingerprint, new System.Collections.ObjectModel.ReadOnlyDictionary<string,string>(Items.Where(x=>x.Review is {SourceConsentRequired:false}).ToDictionary(x=>x.Key,x=>x.Review!.Fingerprint)));
    // Dismissing a review declines its available actions; it cannot erase a safety refusal.
    public BatchUpdateResult Decline()=>new(Items.Select(item=>
    {
        if(item.PreparationFailure is not null||!item.PreparationCancelled&&item.BlockedReason is not null)
            return new BatchItemOutcome(item.Row,BatchItemDisposition.Blocked,item.PreparationFailure?.Message??item.BlockedReason!,PreparationFailure:item.PreparationFailure);
        var result=new AppUpdateResult(false,item.PreparationCancelled?item.BlockedReason??"Preparation cancelled; no installer started.":"No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};
        return new BatchItemOutcome(item.Row,BatchItemDisposition.Cancelled,result.Message,result);
    }).ToArray(),0,true);
    public int DetectedCount=>Items.Count;
    public int ReadyCount=>Items.Count(x=>x.Ready);
    public bool NeedsSourceConsent=>Items.Any(x=>x.Review?.SourceConsentRequired==true);
    // The original row is part of the receipt, including all bound evidence and the
    // explicit absence of a prepared review. A diagnostic message cannot grant consent.
    public string Fingerprint=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
        Items.Select(x=>new { x.Key, x.Row, Review=x.Review?.Fingerprint, x.BlockedReason, x.PreparationCancelled }).ToArray()))));
}
public sealed record BatchQueueConfirmation(string QueueFingerprint,IReadOnlyDictionary<string,string> ExactPreparedReviews);
public sealed record BatchLegalReview(string QueueFingerprint,string ItemKey,string ReviewFingerprint,IReadOnlyList<UpdateAgreement> PackageAgreements)
{ public IReadOnlyList<UpdateAgreement> SourceAgreements { get; init; } = []; }
public sealed record BatchLegalAcceptance(string QueueFingerprint,string ItemKey,string ReviewFingerprint);
public enum BatchItemDisposition
{
    Blocked, NeedsReview, Updated, FinishedUnverified, Failed, Cancelled, Uncertain, PendingRegistration,
    PendingActivation, RestartRequired
}
public sealed record BatchItemOutcome(AppRow Row,BatchItemDisposition Disposition,string Message,AppUpdateResult? NativeResult=null,
    AppUpdatePreparationFailure? PreparationFailure=null)
{
    public AppRow? ConfirmedRow {get;init;} // Selected reviewed target; original Row remains diagnostic evidence.
    public static BatchItemDisposition Classify(AppUpdateResult result)
        =>result.VerifiedUpdated?BatchItemDisposition.Updated
            :result is { Status:"PublisherRestart", InstallerCode:3010 or 1641, RestartReported:true }?BatchItemDisposition.RestartRequired
            :result.Status=="PendingRegistration"&&result.CompletionEvidence==UpdateCompletionEvidence.NativeOperationCompleted?BatchItemDisposition.PendingRegistration
            :result.ReconciliationRequired&&result.CompletionEvidence is not (UpdateCompletionEvidence.NoMutation or UpdateCompletionEvidence.NativeOperationCompleted)?BatchItemDisposition.Uncertain
            :result.Status=="Cancelled"||result.Status=="InstallError"&&(result.InstallerCode is 1223 or 1602||result.HResult is unchecked((int)0x800704C7) or unchecked((int)0x80070642))?BatchItemDisposition.Cancelled
            :result is { NativeStatus: "Ok", Status: "NotUpdated" or "VerificationFailed",
                CompletionEvidence: UpdateCompletionEvidence.NativeOperationCompleted, HResult: null or 0,
                InstallerCode: null or 0 or 3010 or 1641, RestartReported: true } ? BatchItemDisposition.RestartRequired
            :result is { NativeStatus: "Ok", Status: "NotUpdated", PreparationFailure: null,
                CompletionEvidence: UpdateCompletionEvidence.NativeOperationCompleted, HResult: null or 0,
                InstallerCode: null or 0 } ? BatchItemDisposition.PendingActivation
            :result.Status=="Ok"?BatchItemDisposition.FinishedUnverified:BatchItemDisposition.Failed;
    // Re-evaluate the original evidence at activation time; never infer a vendor URL
    // from a failure string or a later, potentially different inventory row.
    public Uri? GetOfficialPage(DateTimeOffset now)=>ProviderPagePolicy.GetAction(Row,now)?.Page ?? ProductPagePolicy.Sanitize(Row,now);
}
public sealed record BatchUpdateProgress(int Position,int TotalCount,AppRow Row,AppUpdateProgress Progress)
{
    public int ReadyCount=>TotalCount; // Compatibility for existing presentation callers.
}
public sealed record BatchUpdateResult(IReadOnlyList<BatchItemOutcome> Items,int AttemptedCount,bool CancellationRequested)
{
    public int UpdatedCount=>Items.Count(x=>x.Disposition==BatchItemDisposition.Updated);
}
