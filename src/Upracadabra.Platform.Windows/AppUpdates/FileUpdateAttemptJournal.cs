using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
namespace Upracadabra.Platform.Windows.AppUpdates;
// One exclusive active slot plus bounded immutable holds for known-terminal operations.
public sealed class FileUpdateAttemptJournal:INativeOutcomeUpdateAttemptJournal,IFreshNativeRetryJournal
{
    public const string FileName="app-update-attempts.jsonl";
    private const int MaximumFile=131072,MaximumRecord=65536,MaximumHeld=256;
    private readonly string root;private readonly TimeProvider clock;
    private static readonly JsonSerializerOptions Json=new(){MaxDepth=32,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
    private static readonly UTF8Encoding Utf8=new(false,true);
    private sealed record BeginRow(int Schema,string Kind,Guid Id,InstalledApp Original,UpdatePlanCandidate Target,DateTimeOffset At);
    private sealed record LegacyTerminalRow(int Schema,string Kind,Guid Id,DateTimeOffset At);
    private sealed record TerminalRow(int Schema,string Kind,Guid Id,DateTimeOffset At,UpdateCompletionEvidence CompletionEvidence=UpdateCompletionEvidence.Unknown,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] NativeOperationOutcome? NativeOutcome=null);
    public FileUpdateAttemptJournal(string root,TimeProvider? timeProvider=null){this.root=root;clock=timeProvider??TimeProvider.System;}
    public async Task<UpdateJournalReadResult> ReadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        JournalFileAccess.RootLease lease;
        try{lease=JournalFileAccess.AcquireRoot(root,false);}
        catch(Win32Exception e)when(e.NativeErrorCode is 2 or 3){return new(UpdateJournalState.Clear,[],"No recorded attempt.");}
        catch(Exception e)when(StorageError(e)){return Unavailable();}
        using(lease)
        {
            try{return await ReadAll(lease,cancellationToken);}
            catch(OperationCanceledException){throw;}
            // A disappearing held entry is unavailable evidence, never a clear root.
            catch(Exception e)when(StorageError(e)){return Unavailable();}
        }
    }
    private async Task<UpdateJournalReadResult> ReadAll(JournalFileAccess.RootLease lease,CancellationToken ct)
    {
        var attempts=new List<UpdateJournalAttempt>();
        var names=Directory.EnumerateFileSystemEntries(lease.Path,"held-*",SearchOption.TopDirectoryOnly).Take(MaximumHeld+1).ToArray();
        if(names.Length>MaximumHeld)throw new IOException("Held attempt budget exceeded.");
        foreach(var path in names.Order(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();var name=Path.GetFileName(path);
            if(name.Length!=43||!name.StartsWith("held-",StringComparison.Ordinal)||!name.EndsWith(".jsonl",StringComparison.Ordinal)
                ||!Guid.TryParseExact(name.Substring(5,32),"N",out var id)||id==Guid.Empty)throw new JsonException("Unsupported held attempt name.");
            await using var file=JournalFileAccess.OpenNamed(lease,name,false,false);
            var attempt=await ReadOne(file,ct);
            if(attempt.Id!=id||attempt.TerminalAt is null||attempt.CompletionEvidence!=UpdateCompletionEvidence.NativeOperationCompleted)
                throw new JsonException("Held evidence is not an explicit matching terminal operation.");
            attempts.Add(attempt);
        }
        try{await using var file=JournalFileAccess.Open(lease,false,false);attempts.Add(await ReadOne(file,ct));}
        catch(Win32Exception e)when(e.NativeErrorCode is 2 or 3){/* No current active slot. */}
        if(attempts.Select(x=>x.Id).Distinct().Count()!=attempts.Count)throw new JsonException("Duplicate attempt identity.");
        return new(attempts.Count==0?UpdateJournalState.Clear:UpdateJournalState.NeedsReconciliation,attempts,
            attempts.Count==0?"No recorded attempt.":"Retained attempt evidence requires the appropriate process/installation checks.");
    }
    // Validate the record while preparing the review. This never opens the
    // journal or reserves an attempt. BeginAsync repeats every check.
    internal static bool CanRecordNative(UpdatePlanningRequest request, UpdatePlanCandidate target, DateTimeOffset now)
    {
        if (target is not { AdapterId: "winget", SourceId: ManifestResolver.PublicSourceId,
            ExecutionAuthority: UpdateExecutionAuthority.NativeInstalledBinding }) return false;
        try { return Compose(request, target, now) is not null; }
        catch (Exception error) when (StorageError(error)) { return false; }
    }

    private static (Guid Id, byte[] Bytes)? Compose(UpdatePlanningRequest request, UpdatePlanCandidate target, DateTimeOffset now)
    {
        var row = new BeginRow(1, "begin", Guid.NewGuid(), request.Installed, target, now);
        if (target.Goal != request.Goal || target.SnapshotFingerprint != request.SnapshotFingerprint
            || request.PriorAttempt != UpdateAttemptState.NotStarted || !Valid(row, now)) return null;
        return (row.Id, Bytes(row));
    }

    public async Task<UpdateJournalWriteResult> BeginAsync(UpdatePlanningRequest request,UpdatePlanCandidate target,CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (Compose(request, target, clock.GetUtcNow()) is not { } row) return NotRecorded();
            if(!UpdateAttemptScopePolicy.Assess(await ReadAsync(cancellationToken),request.Installed).CanStart)return NotRecorded();
            // Recover only explicit terminal bookkeeping. This never upgrades a
            // legacy timestamp or infers completion from an inventory/version.
            UpdateJournalAttempt? active=null;
            try{using var heldRoot=JournalFileAccess.AcquireRoot(root,false);await using var existing=JournalFileAccess.Open(heldRoot,false,false);active=await ReadOne(existing,cancellationToken);}
            catch(Win32Exception e)when(e.NativeErrorCode is 2 or 3){/* Fresh root/active file. */}
            if(active is not null&&!(await PreserveCompletedAsync(active.Id,cancellationToken)).Recorded)return NotRecorded();
            using var lease=JournalFileAccess.AcquireRoot(root,true);
            if(!UpdateAttemptScopePolicy.Assess(await ReadAll(lease,cancellationToken),request.Installed).CanStart)return NotRecorded();
            cancellationToken.ThrowIfCancellationRequested();await using var file=JournalFileAccess.Open(lease,true,true);
            // Once the exclusive slot exists, finish its durable record even if UI cancellation races.
            // Return the id so the coordinator can record NoMutation; never abandon an unowned/partial slot.
            await Append(file,row.Bytes,CancellationToken.None);return new(true,row.Id,"Possible mutation recorded; this is not execution consent.");
        }
        catch(OperationCanceledException){throw;}
        catch(Exception e)when(StorageError(e)){return NotRecorded();}
    }
    public Task<UpdateJournalWriteResult> RecordTerminalObservationAsync(Guid id,CancellationToken ct)
        =>RecordTerminal(id,UpdateCompletionEvidence.Unknown,ct);
    public Task<UpdateJournalWriteResult> RecordCompletionAsync(Guid id,UpdateCompletionEvidence evidence,CancellationToken ct)
        =>evidence is UpdateCompletionEvidence.NoMutation or UpdateCompletionEvidence.NativeOperationCompleted
            ?RecordTerminal(id,evidence,ct):Task.FromResult(NotRecorded());
    public Task<UpdateJournalWriteResult> RecordNativeCompletionAsync(Guid id,UpdateCompletionEvidence evidence,NativeOperationOutcome outcome,CancellationToken ct)
        =>evidence is (UpdateCompletionEvidence.NoMutation or UpdateCompletionEvidence.NativeOperationCompleted)&&ValidOutcome(outcome)
            ?RecordTerminal(id,evidence,ct,outcome):Task.FromResult(NotRecorded());
    private static bool ValidOutcome(NativeOperationOutcome? outcome)=>outcome?.Status is {Length:>0 and <=64} status&&status.All(char.IsAsciiLetterOrDigit);
    private async Task<UpdateJournalWriteResult> RecordTerminal(Guid id,UpdateCompletionEvidence evidence,CancellationToken ct,NativeOperationOutcome? outcome=null)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var lease=JournalFileAccess.AcquireRoot(root,false);await using var file=JournalFileAccess.Open(lease,true,false);
            var attempt=await ReadOne(file,ct);if(attempt.Id!=id)return NotRecorded();
            if(attempt.TerminalAt is not null)return attempt.CompletionEvidence==evidence&&attempt.NativeOutcome==outcome?new(true,id,"Matching terminal observation already recorded."):NotRecorded();
            var at=clock.GetUtcNow();if(at<attempt.StartedAt)return NotRecorded();
            var bytes=evidence==UpdateCompletionEvidence.Unknown?Bytes(new LegacyTerminalRow(1,"terminal",id,at)):Bytes(new TerminalRow(outcome is null?2:3,"terminal",id,at,evidence,outcome));
            await Append(file,bytes,ct);
            return new(true,id,"Terminal observation recorded; not proof of installation health.");
        }
        catch(OperationCanceledException){throw;}
        catch(Exception e)when(StorageError(e)){return NotRecorded();}
    }
    // Trusted current-operation success sink; legacy semantics remain conservative
    // on restart unless this in-process caller completes the matching archive.
    public Task<UpdateJournalWriteResult> ArchiveVerifiedAsync(Guid id,CancellationToken ct)=>Archive(id,true,ct);
    public Task<UpdateJournalWriteResult> PreserveCompletedAsync(Guid id,CancellationToken ct)=>Archive(id,false,ct);
    private async Task<UpdateJournalWriteResult> Archive(Guid id,bool verified,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var lease=JournalFileAccess.AcquireRoot(root,false,allowChildRename:true);
            FileStream? active=null;
            try{active=JournalFileAccess.Open(lease,true,false,allowRename:true);}
            catch(Win32Exception e)when(verified&&e.NativeErrorCode is 2 or 3){/* Begin recovery may have moved this exact terminal to held. */}
            if(active is not null)
            {
                await using(active)
                {
                    var attempt=await ReadOne(active,ct);
                    if(attempt.Id==id)return FinishArchive(active,lease,attempt,verified,ct);
                }
            }
            if(!verified||id==Guid.Empty)return NotRecorded();
            // Only the trusted current-operation verified-success sink can finalize
            // its exact moved hold. A newer active slot is never renamed or edited.
            await using var held=JournalFileAccess.OpenNamed(lease,$"held-{id:N}.jsonl",true,false,allowRename:true);
            var completed=await ReadOne(held,ct);
            if(completed.Id!=id||completed.TerminalAt is null||completed.CompletionEvidence!=UpdateCompletionEvidence.NativeOperationCompleted)return NotRecorded();
            return FinishArchive(held,lease,completed,true,ct);
        }
        catch(OperationCanceledException){throw;}
        catch(Exception e)when(StorageError(e)){return NotRecorded();}
    }
    private static UpdateJournalWriteResult FinishArchive(FileStream file,JournalFileAccess.RootLease lease,UpdateJournalAttempt attempt,bool verified,CancellationToken ct)
    {
        if(attempt.TerminalAt is null||!verified&&attempt.CompletionEvidence==UpdateCompletionEvidence.Unknown)return NotRecorded();
        var prefix=verified||attempt.CompletionEvidence==UpdateCompletionEvidence.NoMutation?"completed":"held";
        if(prefix=="held"&&Directory.EnumerateFileSystemEntries(lease.Path,"held-*",SearchOption.TopDirectoryOnly).Take(MaximumHeld).Count()>=MaximumHeld)return NotRecorded();
        file.Flush(flushToDisk:true);ct.ThrowIfCancellationRequested();JournalFileAccess.Archive(file,lease,attempt.Id,prefix);
        return new(true,attempt.Id,prefix=="held"?"Completed operation retained for this installation.":"Current operation evidence archived; original bytes retained.");
    }
    private const string NativeRetryEvidence="Native operation ended; newly prepared exact native target permits fresh owner-confirmed retry. No installation health or success claimed.";
    private sealed record NativeRetryReceipt(int Schema,Guid Id,string OriginalHash,string SnapshotFingerprint,UpdatePlanCandidate PreparedTarget,DateTimeOffset PreparedAt,string Evidence);
    public async Task<UpdateJournalWriteResult> ArchiveForFreshNativeRetryAsync(UpdatePlanningRequest request,UpdatePlanCandidate target,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var now=clock.GetUtcNow();var row=new BeginRow(1,"begin",Guid.NewGuid(),request.Installed,target,now);
            if(target.Goal!=request.Goal||request.PriorAttempt!=UpdateAttemptState.NotStarted||target.SnapshotFingerprint!=request.SnapshotFingerprint
                ||target.AdapterId!="winget"||target.SourceId!=ManifestResolver.PublicSourceId||target.ExecutionAuthority!=UpdateExecutionAuthority.NativeInstalledBinding
                ||target.Goal.VersionKind!=UpdateVersionKind.NativePackage||!Valid(row,now))return NotRecorded();
            using var lease=JournalFileAccess.AcquireRoot(root,false,allowChildRename:true);var read=await ReadAll(lease,ct);var gate=UpdateAttemptScopePolicy.Assess(read,request.Installed);
            if(gate.GlobalUncertainty||gate.CanStart)return NotRecorded();
            var relevant=read.Attempts.Where(x=>UpdateAttemptScopePolicy.PossiblySameInstance(x.Original,request.Installed)).ToArray();
            if(relevant.Length!=1)return NotRecorded();var prior=relevant[0];
            if(prior.CompletionEvidence!=UpdateCompletionEvidence.NativeOperationCompleted||prior.TerminalAt is not { } terminal||target.CheckedAt<=terminal
                ||prior.Target.AdapterId!=target.AdapterId||prior.Target.SourceId!=target.SourceId||prior.Target.PackageId!=target.PackageId
                ||prior.Original.Scope!=request.Installed.Scope||prior.Original.Architecture!=request.Installed.Architecture||prior.Original.Channel!=request.Installed.Channel)return NotRecorded();
            var name=$"held-{prior.Id:N}.jsonl";
            try{await using var active=JournalFileAccess.Open(lease,false,false);if((await ReadOne(active,ct)).Id==prior.Id)name=FileName;}
            catch(Win32Exception error)when(error.NativeErrorCode is 2 or 3){}
            await using var file=JournalFileAccess.OpenNamed(lease,name,true,false,allowRename:true);var exact=await ReadOne(file,ct);
            if(exact.Id!=prior.Id||exact.TerminalAt!=terminal||exact.CompletionEvidence!=UpdateCompletionEvidence.NativeOperationCompleted)return NotRecorded();
            file.Position=0;var hash=Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file,ct));
            var receipt=new NativeRetryReceipt(1,prior.Id,hash,request.SnapshotFingerprint,target,target.CheckedAt,NativeRetryEvidence);
            try{await using var saved=JournalFileAccess.OpenRetryReceipt(lease,prior.Id,true);await Append(saved,Bytes(receipt),CancellationToken.None);}
            catch(Win32Exception error)when(error.NativeErrorCode is 80 or 183)
            {
                await using var saved=JournalFileAccess.OpenRetryReceipt(lease,prior.Id,false);if(saved.Length is <=0 or >4096)return NotRecorded();var bytes=new byte[(int)saved.Length];await saved.ReadExactlyAsync(bytes,ct);using var document=JsonDocument.Parse(bytes,new(){MaxDepth=32});Unique(document.RootElement);var old=JsonSerializer.Deserialize<NativeRetryReceipt>(bytes,Json);
                if(old?.Schema!=1||old.Id!=prior.Id||old.OriginalHash!=hash||old.SnapshotFingerprint!=request.SnapshotFingerprint||old.Evidence!=NativeRetryEvidence||old.PreparedTarget is null
                    ||old.PreparedAt<=terminal||old.PreparedAt>now||now-old.PreparedAt>TimeSpan.FromMinutes(5)||old.PreparedAt>target.CheckedAt
                    ||old.PreparedTarget.CheckedAt!=old.PreparedAt||(old.PreparedTarget with{CheckedAt=target.CheckedAt})!=target)return NotRecorded();
            }
            ct.ThrowIfCancellationRequested();file.Flush(true);JournalFileAccess.Archive(file,lease,prior.Id,"completed");return new(true,prior.Id,"Known-ended operation preserved as history for a fresh native retry; no success claimed.");
        }
        catch(OperationCanceledException){throw;}catch(Exception error)when(StorageError(error)){return NotRecorded();}
    }
    public async Task<string?> ReadActiveHashAsync(Guid id,CancellationToken ct)
    {
        try{using var lease=JournalFileAccess.AcquireRoot(root,false);await using var file=JournalFileAccess.Open(lease,false,false);var attempt=await ReadOne(file,ct);if(attempt.Id!=id)return null;file.Position=0;return Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file,ct));}
        catch(OperationCanceledException){throw;}catch(Exception error)when(StorageError(error)){return null;}
    }
    private sealed record RecoveryReceipt(int Schema,Guid Id,string OriginalHash,string LogHash,DateTimeOffset CheckedAt,string Evidence);
    public async Task<UpdateJournalWriteResult> ArchiveProvenDownloadCancellationAsync(DownloadCancellationProof proof,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var now=clock.GetUtcNow();if(proof.CheckedAt>now||now-proof.CheckedAt>TimeSpan.FromSeconds(30))return NotRecorded();
            using var lease=JournalFileAccess.AcquireRoot(root,false,allowChildRename:true);await using var file=JournalFileAccess.Open(lease,true,false,allowRename:true);
            var attempt=await ReadOne(file,ct);file.Position=0;var hash=Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file,ct));
            if(attempt.Id!=proof.AttemptId||attempt.TerminalAt is null||attempt.CompletionEvidence!=UpdateCompletionEvidence.Unknown||hash!=proof.OriginalHash)return NotRecorded();
            var receipt=new RecoveryReceipt(1,attempt.Id,hash,proof.LogHash,proof.CheckedAt,"Exact native download aborted before install; no active operation; original registration unchanged.");
            try{await using var saved=JournalFileAccess.OpenRecoveryReceipt(lease,attempt.Id,true);await Append(saved,Bytes(receipt),CancellationToken.None);}
            catch(Win32Exception error)when(error.NativeErrorCode is 80 or 183)
            {
                await using var saved=JournalFileAccess.OpenRecoveryReceipt(lease,attempt.Id,false);if(saved.Length is <=0 or >4096)return NotRecorded();var data=new byte[(int)saved.Length];await saved.ReadExactlyAsync(data,ct);var prior=JsonSerializer.Deserialize<RecoveryReceipt>(data,Json);
                if(prior?.Schema!=1||prior.Id!=attempt.Id||prior.OriginalHash!=hash||prior.LogHash!=proof.LogHash)return NotRecorded();
            }
            ct.ThrowIfCancellationRequested();file.Flush(true);JournalFileAccess.Archive(file,lease,attempt.Id,"completed");return new(true,attempt.Id,"Proven cancelled download archived; original bytes and recovery evidence retained.");
        }
        catch(OperationCanceledException){throw;}catch(Exception error)when(StorageError(error)){return NotRecorded();}
    }
    // Exact record re-read and hashing occur under the same held ancestry/file rules as normal journal writes.
    private async Task<string> DependencyRecordName(JournalFileAccess.RootLease lease,Guid id,CancellationToken ct)
    {
        try{await using var active=JournalFileAccess.Open(lease,false,false);if((await ReadOne(active,ct)).Id==id)return FileName;}
        catch(Win32Exception error)when(error.NativeErrorCode is 2 or 3){}
        return $"held-{id:N}.jsonl";
    }
    internal async Task<string?> ReadDependencyHashAsync(UpdateJournalAttempt expected,CancellationToken ct)
    {
        try
        {
            using var lease=JournalFileAccess.AcquireRoot(root,false);
            await using var file=JournalFileAccess.OpenNamed(lease,await DependencyRecordName(lease,expected.Id,ct),false,false);
            var actual=await ReadOne(file,ct);
            if(actual.Id!=expected.Id||actual.TerminalAt!=expected.TerminalAt||actual.Target!=expected.Target
                ||DependencyRegistrationRecovery.Bind(actual) is null||UpdatePlanningRequest.Fingerprint(actual.Original)!=UpdatePlanningRequest.Fingerprint(expected.Original))return null;
            file.Position=0;return Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file,ct));
        }
        catch(OperationCanceledException){throw;}catch(Exception error)when(StorageError(error)){return null;}
    }
    private sealed record ActivationReceipt(int Schema,Guid Id,string OriginalHash,string SnapshotFingerprint,DateTimeOffset TerminalAt,
        UpdaterDependencyTarget Target,string UserSid,DependencyRegistration Registration,DateTimeOffset CheckedAt,string Evidence);
    internal async Task<UpdateJournalWriteResult> ArchiveDependencyActivationAsync(DependencyActivationProof proof,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var now=clock.GetUtcNow();if(proof.AttemptId==Guid.Empty||proof.CheckedAt>now||now-proof.CheckedAt>TimeSpan.FromSeconds(30))return NotRecorded();
            using var lease=JournalFileAccess.AcquireRoot(root,false,allowChildRename:true);
            await using var file=JournalFileAccess.OpenNamed(lease,await DependencyRecordName(lease,proof.AttemptId,ct),true,false,allowRename:true);
            var exact=await ReadOne(file,ct);var target=DependencyRegistrationRecovery.Bind(exact);
            file.Position=0;var hash=Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file,ct));
            if(exact.Id!=proof.AttemptId||exact.TerminalAt!=proof.TerminalAt||hash!=proof.OriginalHash||target is null||target!=proof.Target
                ||target.OriginalFingerprint!=proof.SnapshotFingerprint||!UpdaterDependencyPolicy.Activated(target,proof.UserSid,[proof.Registration]))return NotRecorded();
            var receipt=new ActivationReceipt(1,exact.Id,hash,proof.SnapshotFingerprint,proof.TerminalAt,target,proof.UserSid,proof.Registration,proof.CheckedAt,
                "Explicit native completion and fresh exact initiating-user main-package OS activation. Original record bytes retained.");
            try{await using var saved=JournalFileAccess.OpenActivationReceipt(lease,exact.Id,true);await Append(saved,Bytes(receipt),CancellationToken.None);}
            catch(Win32Exception error)when(error.NativeErrorCode is 80 or 183)
            {
                await using var saved=JournalFileAccess.OpenActivationReceipt(lease,exact.Id,false);if(saved.Length is <=0 or >8192)return NotRecorded();
                var bytes=new byte[(int)saved.Length];await saved.ReadExactlyAsync(bytes,ct);using var document=JsonDocument.Parse(bytes);Unique(document.RootElement);
                var previous=JsonSerializer.Deserialize<ActivationReceipt>(bytes,Json);
                if(previous is null||previous with{CheckedAt=receipt.CheckedAt}!=receipt||previous.CheckedAt>now)return NotRecorded();
            }
            ct.ThrowIfCancellationRequested();file.Flush(true);JournalFileAccess.Archive(file,lease,exact.Id,"completed");
            return new(true,exact.Id,"Exact dependency activation verified; original bytes and immutable receipt retained.");
        }
        catch(OperationCanceledException){throw;}catch(Exception error)when(StorageError(error)){return NotRecorded();}
    }
    private async Task<UpdateJournalAttempt> ReadOne(FileStream file,CancellationToken ct)
    {
        if(file.Length is <=0 or >MaximumFile)throw new JsonException("Invalid journal size.");
        var bytes=new byte[(int)file.Length];file.Position=0;await file.ReadExactlyAsync(bytes,ct);
        if(bytes[^1]!=10)throw new JsonException("Incomplete journal record.");
        var lines=Utf8.GetString(bytes).Split('\n');if(lines.Length is <2 or >3)throw new JsonException("Unsupported journal sequence.");
        BeginRow? begin=null;DateTimeOffset? terminal=null;var completion=UpdateCompletionEvidence.Unknown;NativeOperationOutcome? outcome=null;var now=clock.GetUtcNow();
        for(var i=0;i<lines.Length-1;i++)
        {
            ct.ThrowIfCancellationRequested();var line=lines[i];if(Utf8.GetByteCount(line)>MaximumRecord)throw new JsonException("Journal record exceeds budget.");
            using var document=JsonDocument.Parse(line,new(){MaxDepth=32});Unique(document.RootElement);
            if(i==0){begin=JsonSerializer.Deserialize<BeginRow>(line,Json);if(begin is null||!Valid(begin,now,true))throw new JsonException("Invalid begin record.");}
            else
            {
                var end=JsonSerializer.Deserialize<TerminalRow>(line,Json);
                if(end is null||end.Kind!="terminal"||end.Id!=begin!.Id||end.At<begin.At||end.At>now
                    ||end.Schema==1&&end.CompletionEvidence!=UpdateCompletionEvidence.Unknown
                    ||end.Schema is (2 or 3)&&end.CompletionEvidence is not (UpdateCompletionEvidence.NoMutation or UpdateCompletionEvidence.NativeOperationCompleted)
                    ||end.Schema is (1 or 2)&&end.NativeOutcome is not null
                    ||end.Schema==3&&!ValidOutcome(end.NativeOutcome)
                    ||end.Schema is not (1 or 2 or 3))throw new JsonException("Invalid terminal record.");
                terminal=end.At;completion=end.CompletionEvidence;outcome=end.NativeOutcome;
            }
        }
        return new(begin!.Id,begin.Original,begin.Target,begin.At,terminal,completion,outcome);
    }
    private static bool Valid(BeginRow row,DateTimeOffset now,bool historical=false)
    {
        var target=row.Target;var app=row.Original;
        if(row.Schema!=1||row.Kind!="begin"||row.Id==Guid.Empty||row.At==default||row.At>now||app is null||target?.Goal is null)return false;
        if (target.AdapterId == PythonSetupPolicy.Adapter)
            return PythonSetupBackend.ValidAttempt(app, target, row.At);
        if(target.ExecutionAuthority==UpdateExecutionAuthority.VendorSameInstallation)
            return target.AdapterId==FirefoxVendorPolicy.Adapter&&target.SourceId==FirefoxVendorPolicy.Source&&target.PackageId==FirefoxVendorPolicy.Package
                &&target.VendorReceipt is {} receipt&&(historical?receipt.ValidHistorical(app,row.At):receipt.Valid(app,row.At))&&target.SnapshotFingerprint==UpdatePlanningRequest.Fingerprint(app)
                &&target.Goal==new UpdateProductGoal(FirefoxVendorPolicy.Package,receipt.Target.Version,"release",ReleaseAuthority.OfficialVendor)
                &&target.PackageVersion==receipt.Target.Version&&target.InstalledProductVersion==app.InstalledVersion
                &&target.Scope==app.Scope&&target.Architecture==app.Architecture&&target.Relation==VersionRelation.Greater&&target.CheckedAt==receipt.CheckedAt;
        if(target.VendorReceipt is not null)return false;
        if(UpdateReconciliationPolicy.Assess(new(app,row.At,row.At),new([app],[],now),now).State!=UpdateReconciliationState.RegistrationUnchanged
            &&!(target.ExecutionAuthority==UpdateExecutionAuthority.NativeInstalledBinding&&target.AdapterId=="winget"
                &&target.SourceId==ManifestResolver.PublicSourceId&&UpdateReconciliationPolicy.CanPersistNativeOriginal(app)))return false;
        return target.SnapshotFingerprint==UpdatePlanningRequest.Fingerprint(app) && Identifier(target.AdapterId) && Identifier(target.SourceId)
            && Identifier(target.PackageId) && Identifier(target.Goal.ProductId) && Known(target.PackageVersion) && Known(target.Goal.Version)
            && Known(target.InstalledProductVersion) && target.Goal.Channel==app.Channel && Enum.IsDefined(target.Goal.Authority)
            && Enum.IsDefined(target.Goal.VersionKind) && target.Scope==app.Scope && target.Architecture==app.Architecture
            && target.Relation==VersionRelation.Greater && target.Goal.Version!=app.InstalledVersion && target.Goal.Version!=target.InstalledProductVersion
            && (target.Goal.VersionKind!=UpdateVersionKind.NativePackage||target.PackageVersion==target.Goal.Version)
            && target.CheckedAt<=row.At && row.At-target.CheckedAt<=TimeSpan.FromMinutes(5)
            && (target.ExecutionAuthority==UpdateExecutionAuthority.NativeInstalledBinding && target.AdapterId=="winget"
                ||target.ExecutionAuthority==UpdateExecutionAuthority.ExistingManagerOwnership && target.AdapterId is "scoop" or "chocolatey");
    }
    private static bool Identifier(string? value)=>!string.IsNullOrWhiteSpace(value)&&value.Length<=256&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '_' or '-' or ':' or '+');
    private static bool Known(string? value)=>!string.IsNullOrWhiteSpace(value)&&value.Length<=256&&!value.Trim().Equals("unknown",StringComparison.OrdinalIgnoreCase)&&!value.Any(char.IsControl);
    private static byte[] Bytes<T>(T row)
    {var bytes=Utf8.GetBytes(JsonSerializer.Serialize(row,Json)+"\n");if(bytes.Length>MaximumRecord)throw new JsonException("Journal record exceeds budget.");return bytes;}
    private static async Task Append(FileStream file,byte[] bytes,CancellationToken ct)
    {ct.ThrowIfCancellationRequested();if(file.Length+bytes.Length>MaximumFile)throw new IOException("Journal budget exceeded.");file.Position=file.Length;await file.WriteAsync(bytes,ct);await file.FlushAsync(ct);file.Flush(flushToDisk:true);ct.ThrowIfCancellationRequested();}
    private static void Unique(JsonElement element)
    {if(element.ValueKind==JsonValueKind.Object){var names=new HashSet<string>(StringComparer.Ordinal);foreach(var property in element.EnumerateObject()){if(!names.Add(property.Name))throw new JsonException("Duplicate journal field.");Unique(property.Value);}}else if(element.ValueKind==JsonValueKind.Array)foreach(var child in element.EnumerateArray())Unique(child);}
    private static bool StorageError(Exception e)=>e is IOException or UnauthorizedAccessException or Win32Exception or JsonException or ArgumentException or InvalidOperationException or NotSupportedException;
    private static UpdateJournalReadResult Unavailable()=>new(UpdateJournalState.Unavailable,[],"The attempt journal is unavailable or incomplete. Reconciliation is required.");
    private static UpdateJournalWriteResult NotRecorded()=>new(false,null,"The attempt could not be recorded safely. Do not start an installer.");
}
