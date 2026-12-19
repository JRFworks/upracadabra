using Upracadabra.Core.Inventory;
namespace Upracadabra.Core.AppUpdates;
public enum UpdateJournalState { Clear, NeedsReconciliation, Unavailable }
public enum UpdateCompletionEvidence { Unknown, NoMutation, NativeOperationCompleted }
public sealed record NativeOperationOutcome(string Status,int? HResult,uint? InstallerCode,bool RestartReported);
public sealed class UpdateJournalAttempt
{
    public UpdateJournalAttempt(Guid id,InstalledApp original,UpdatePlanCandidate target,DateTimeOffset startedAt,DateTimeOffset? terminalAt,UpdateCompletionEvidence completionEvidence=UpdateCompletionEvidence.Unknown,NativeOperationOutcome? nativeOutcome=null)
    {NativeOutcome=nativeOutcome;CompletionEvidence=completionEvidence;Id=id;Original=new UpdateReconciliationRequest(original,startedAt,terminalAt).Original;Target=target;StartedAt=startedAt;TerminalAt=terminalAt;}
    public Guid Id {get;} public InstalledApp Original {get;} public UpdatePlanCandidate Target {get;}
    public NativeOperationOutcome? NativeOutcome {get;}
    public UpdateCompletionEvidence CompletionEvidence {get;}
    public DateTimeOffset StartedAt {get;} public DateTimeOffset? TerminalAt {get;}
    public UpdateReconciliationRequest ReconciliationRequest=>new(Original,StartedAt,TerminalAt);
}
public sealed class UpdateJournalReadResult
{
    public UpdateJournalReadResult(UpdateJournalState state,IEnumerable<UpdateJournalAttempt> attempts,string reason)
    {State=state;Attempts=Array.AsReadOnly(attempts.ToArray());Reason=reason;}
    public UpdateJournalState State {get;} public IReadOnlyList<UpdateJournalAttempt> Attempts {get;} public string Reason {get;}
}
public sealed record UpdateJournalWriteResult(bool Recorded,Guid? AttemptId,string Reason);
// Persistence only: no execution, receipt, resolution, expiry or delete authority.
public interface IUpdateAttemptJournal
{
    Task<UpdateJournalReadResult> ReadAsync(CancellationToken cancellationToken);
    Task<UpdateJournalWriteResult> BeginAsync(UpdatePlanningRequest request,UpdatePlanCandidate target,CancellationToken cancellationToken);
    Task<UpdateJournalWriteResult> RecordTerminalObservationAsync(Guid attemptId,CancellationToken cancellationToken);
}

// Trusted in-process completion sink; ordinary reconciliation never clears an attempt.
public interface IVerifiedUpdateAttemptJournal:IUpdateAttemptJournal
{
    Task<UpdateJournalWriteResult> ArchiveVerifiedAsync(Guid attemptId,CancellationToken cancellationToken);
}

// Only the registered operation coordinator supplies explicit completion evidence.
// This is not a UI acknowledgement or inventory-driven resolution interface.
public interface ICompletedUpdateAttemptJournal:IVerifiedUpdateAttemptJournal
{
    Task<UpdateJournalWriteResult> RecordCompletionAsync(Guid attemptId,UpdateCompletionEvidence evidence,CancellationToken cancellationToken);
    Task<UpdateJournalWriteResult> PreserveCompletedAsync(Guid attemptId,CancellationToken cancellationToken);
}

// A known-ended native attempt may be retained as history after a new, exact native
// preparation. This is never inventory-only clearing or execution consent.
public interface IFreshNativeRetryJournal:IVerifiedUpdateAttemptJournal
{
 Task<UpdateJournalWriteResult> ArchiveForFreshNativeRetryAsync(UpdatePlanningRequest request,UpdatePlanCandidate target,CancellationToken cancellationToken);
}

// Optional versioned terminal outcome. Existing schema-1/2 records are never promoted or rewritten.
public interface INativeOutcomeUpdateAttemptJournal:ICompletedUpdateAttemptJournal
{
 Task<UpdateJournalWriteResult> RecordNativeCompletionAsync(Guid attemptId,UpdateCompletionEvidence evidence,NativeOperationOutcome outcome,CancellationToken ct);
}
