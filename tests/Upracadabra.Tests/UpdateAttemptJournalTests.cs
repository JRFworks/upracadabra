using System.Text.Json.Nodes;
using System.Runtime.InteropServices;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class UpdateAttemptJournalTests:IDisposable
{
    private readonly string directory=Path.Combine(Path.GetTempPath(),"Upracadabra-journal-"+Guid.NewGuid().ToString("N"));
    private string Root=>Path.Combine(directory,"data");private string FilePath=>Path.Combine(Root,FileUpdateAttemptJournal.FileName);
    private static readonly DateTimeOffset Now=new(2026,10,14,22,0,0,TimeSpan.Zero);
    private sealed class Clock:TimeProvider{public override DateTimeOffset GetUtcNow()=>Now;}
    private FileUpdateAttemptJournal Journal=>new(Root,new Clock());
    private static UpdatePlanningRequest Request()
    {
        var app=new InstalledApp("copy","CanvasCraft","Fixture publisher","1.0","x64","machine","stable",["synthetic"])
        {ProductCode="copy-code",InstallerType="inno",IdentityEvidence=[new("registry","copy","CanvasCraft","Fixture publisher","1.0","machine","64")]};
        return new(app,new("fixture-product","2.0","stable",ReleaseAuthority.CommunityCatalog),new(UpdateOwnershipState.NoSupportedManager,UpdatePlanningRequest.Fingerprint(app),Now));
    }
    private static UpdatePlanCandidate Target(UpdatePlanningRequest r)=>new("winget",r.SnapshotFingerprint,r.Goal,"fixture-source","Fixture.Package","2.0", "1.0","machine","x64",VersionRelation.Greater,UpdateExecutionAuthority.NativeInstalledBinding,Now);
    private async Task<Guid> Begin(){var r=Request();var result=await Journal.BeginAsync(r,Target(r),default);Assert.True(result.Recorded,result.Reason);return result.AttemptId!.Value;}
    [Fact]public async Task MissingJournalReadHasNoFilesystemSideEffects()
    {var result=await Journal.ReadAsync(default);Assert.Equal(UpdateJournalState.Clear,result.State);Assert.Empty(result.Attempts);Assert.False(Directory.Exists(Root));}
    [Fact]public async Task BeginSurvivesAnotherStoreInstanceWithoutExecutionAuthority()
    {var id=await Begin();var result=await Journal.ReadAsync(default);Assert.Equal(UpdateJournalState.NeedsReconciliation,result.State);var attempt=Assert.Single(result.Attempts);Assert.Equal(id,attempt.Id);Assert.Equal(Request().SnapshotFingerprint,UpdatePlanningRequest.Fingerprint(attempt.Original));Assert.Null(attempt.TerminalAt);Assert.Equal(UpdateReconciliationState.OperationUnresolved,UpdateReconciliationPolicy.Assess(attempt.ReconciliationRequest,null,Now).State);}
    [Fact]public async Task TerminalObservationIsDurableAndNeverClearsPossibleMutation()
    {var id=await Begin();Assert.True((await Journal.RecordTerminalObservationAsync(id,default)).Recorded);var result=await Journal.ReadAsync(default);Assert.Equal(UpdateJournalState.NeedsReconciliation,result.State);Assert.Equal(Now,Assert.Single(result.Attempts).TerminalAt);Assert.Equal(2,File.ReadAllLines(FilePath).Length);}
    [Fact]public async Task SecondBeginCannotOverwriteOriginalEvidence()
    {await Begin();var before=File.ReadAllBytes(FilePath);var r=Request();Assert.False((await Journal.BeginAsync(r,Target(r),default)).Recorded);Assert.Equal(before,File.ReadAllBytes(FilePath));}
    [Fact]public async Task WrongTerminalIdCannotChangeTheFile()
    {await Begin();var before=File.ReadAllBytes(FilePath);Assert.False((await Journal.RecordTerminalObservationAsync(Guid.NewGuid(),default)).Recorded);Assert.Equal(before,File.ReadAllBytes(FilePath));}
    [Fact]public async Task RepeatedTerminalObservationIsIdempotent()
    {var id=await Begin();await Journal.RecordTerminalObservationAsync(id,default);var before=File.ReadAllBytes(FilePath);Assert.True((await Journal.RecordTerminalObservationAsync(id,default)).Recorded);Assert.Equal(before,File.ReadAllBytes(FilePath));}
    [Theory][InlineData("empty")][InlineData("partial")][InlineData("schema")][InlineData("kind")][InlineData("duplicate-field")][InlineData("oversize")][InlineData("large-record")][InlineData("fingerprint")][InlineData("future")][InlineData("duplicate-begin")][InlineData("orphan-terminal")]
    public async Task CorruptOrIncompleteJournalIsUnavailableAndNeverClear(string change)
    {
        await Begin();var text=File.ReadAllText(FilePath);var node=JsonNode.Parse(text)!;
        switch(change){case "empty":text="";break;case "partial":text=text.TrimEnd();break;case "schema":node["Schema"]=99;text=node.ToJsonString()+"\n";break;
            case "kind":node["Kind"]="resolved";text=node.ToJsonString()+"\n";break;case "duplicate-field":text="{\"Schema\":99,"+text[1..];break;
            case "oversize":text=new string('x',131073);break;case "large-record":text="{\"padding\":\""+new string('x',65536)+"\"}\n";break;
            case "fingerprint":node["Target"]!["SnapshotFingerprint"]="wrong";text=node.ToJsonString()+"\n";break;
            case "future":node["At"]=Now.AddDays(1).ToString("O");text=node.ToJsonString()+"\n";break;
            case "duplicate-begin":text+=text;break;case "orphan-terminal":text="{\"Schema\":1,\"Kind\":\"terminal\",\"Id\":\""+Guid.NewGuid()+"\",\"At\":\""+Now.ToString("O")+"\"}\n";break;}
        await File.WriteAllTextAsync(FilePath,text);var result=await Journal.ReadAsync(default);Assert.Equal(UpdateJournalState.Unavailable,result.State);Assert.Empty(result.Attempts);
        var r=Request();Assert.False((await Journal.BeginAsync(r,Target(r),default)).Recorded);Assert.Equal(text,File.ReadAllText(FilePath));
    }
    [Fact]public async Task ExclusiveContentionCannotReadClearOrAppend()
    {var id=await Begin();using var held=new FileStream(FilePath,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Assert.Equal(UpdateJournalState.Unavailable,(await Journal.ReadAsync(default)).State);Assert.False((await Journal.RecordTerminalObservationAsync(id,default)).Recorded);}
    [Fact]public async Task CancellationBeforeBeginCreatesNoMarker()
    {using var c=new CancellationTokenSource();c.Cancel();var r=Request();await Assert.ThrowsAsync<OperationCanceledException>(()=>Journal.BeginAsync(r,Target(r),c.Token));Assert.False(Directory.Exists(Root));await Assert.ThrowsAsync<OperationCanceledException>(()=>Journal.ReadAsync(c.Token));}
    [Theory][InlineData("copy")][InlineData("goal")][InlineData("scope")][InlineData("version")][InlineData("future")][InlineData("relation")]
    public async Task UnboundOrNonNewerTargetIsNotRecorded(string field)
    {var r=Request();var target=Target(r);target=field switch{"copy"=>target with{SnapshotFingerprint="wrong"},"goal"=>target with{Goal=target.Goal with{Version="9.0"}},"scope"=>target with{Scope="user"},"version"=>target with{PackageVersion="unknown"},"future"=>target with{CheckedAt=Now.AddSeconds(1)},_=>target with{Relation=VersionRelation.Equal}};Assert.False((await Journal.BeginAsync(r,target,default)).Recorded);Assert.False(File.Exists(FilePath));}
    [Theory][InlineData("relative")][InlineData("unc")][InlineData("device")][InlineData("stream")][InlineData("root")]
    public async Task UnsafeRootsAreUnavailableWithoutCreation(string field)
    {var path=field switch{"relative"=>"relative-journal","unc"=>@"\\fixture.invalid\share\journal","device"=>@"\\?\C:\journal","stream"=>Root+":stream",_=>Path.GetPathRoot(Root)!};var j=new FileUpdateAttemptJournal(path,new Clock());Assert.Equal(UpdateJournalState.Unavailable,(await j.ReadAsync(default)).State);var r=Request();Assert.False((await j.BeginAsync(r,Target(r),default)).Recorded);}
    [Fact]public async Task MultipleHardLinksAreRejectedBeforeTerminalWrite()
    {var id=await Begin();var alias=Path.Combine(directory,"alias.jsonl");Assert.True(CreateHardLink(alias,FilePath,IntPtr.Zero));var before=File.ReadAllBytes(FilePath);Assert.Equal(UpdateJournalState.Unavailable,(await Journal.ReadAsync(default)).State);Assert.False((await Journal.RecordTerminalObservationAsync(id,default)).Recorded);Assert.Equal(before,File.ReadAllBytes(alias));}
    [DllImport("kernel32.dll",EntryPoint="CreateHardLinkW",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool CreateHardLink(string name,string existing,IntPtr security);
    private sealed class FakeJournal(Func<int,UpdateJournalReadResult> read):IUpdateAttemptJournal
    {public int Reads,Writes;public Task<UpdateJournalReadResult> ReadAsync(CancellationToken ct){ct.ThrowIfCancellationRequested();return Task.FromResult(read(++Reads));}public Task<UpdateJournalWriteResult> BeginAsync(UpdatePlanningRequest r,UpdatePlanCandidate t,CancellationToken ct){Writes++;throw new InvalidOperationException();}public Task<UpdateJournalWriteResult> RecordTerminalObservationAsync(Guid id,CancellationToken ct){Writes++;throw new InvalidOperationException();}}
    private sealed class Adapter(Func<UpdatePlanningRequest,UpdatePlanProbe> prepare,string id="winget",UpdateAdapterKind kind=UpdateAdapterKind.WinGet):IUpdatePlanAdapter
    {public string Id=>id;public UpdateAdapterKind Kind=>kind;public int Calls;public Task<UpdatePlanProbe> PreparePlanAsync(UpdatePlanningRequest r,CancellationToken ct){ct.ThrowIfCancellationRequested();Calls++;return Task.FromResult(prepare(r));}}
    [Theory][InlineData(UpdateJournalState.NeedsReconciliation)][InlineData(UpdateJournalState.Unavailable)]
    public async Task JournalBlocksPreparationAndLaterRouting(UpdateJournalState state)
    {var journal=new FakeJournal(_=>new(state,[],"Synthetic state"));var inner=new Adapter(r=>new(UpdatePlanProbeState.Eligible,"Ready",Target(r)));var wrapped=new JournaledUpdatePlanAdapter(inner,journal);var result=await new TieredUpdatePlanner([wrapped],new Clock()).PrepareAsync(Request(),default);Assert.Equal(UpdatePlanOutcome.ReconciliationRequired,result.Outcome);Assert.Equal(0,inner.Calls);Assert.Equal(0,journal.Writes);}
    [Fact]public async Task ClearJournalPermitsReadOnlyProbeAndChecksAgainAfterward()
    {var journal=new FakeJournal(_=>new(UpdateJournalState.Clear,[],"Clear"));var inner=new Adapter(r=>new(UpdatePlanProbeState.Eligible,"Ready",Target(r)));var result=await new JournaledUpdatePlanAdapter(inner,journal).PreparePlanAsync(Request(),default);Assert.Equal(UpdatePlanProbeState.Eligible,result.State);Assert.Equal(1,inner.Calls);Assert.Equal(2,journal.Reads);Assert.Equal(0,journal.Writes);}
    [Theory][InlineData(false)][InlineData(true)]public async Task JournalChangeDuringPreparationDiscardsSuccessOrSourceFailure(bool fails)
    {var journal=new FakeJournal(n=>new(n==1?UpdateJournalState.Clear:UpdateJournalState.NeedsReconciliation,[],"Changed"));var inner=new Adapter(r=>fails?throw new IOException("Synthetic check failure"):new(UpdatePlanProbeState.Eligible,"Ready",Target(r)));var result=await new JournaledUpdatePlanAdapter(inner,journal).PreparePlanAsync(Request(),default);Assert.Equal(UpdatePlanProbeState.Indeterminate,result.State);Assert.Null(result.Candidate);Assert.Equal(2,journal.Reads);}
    [Fact]public async Task JournalReadFailureIsIndeterminateRatherThanFallback()
    {var journal=new FakeJournal(_=>throw new IOException("Synthetic unavailable file"));var inner=new Adapter(_=>throw new InvalidOperationException());Assert.Equal(UpdatePlanProbeState.Indeterminate,(await new JournaledUpdatePlanAdapter(inner,journal).PreparePlanAsync(Request(),default)).State);Assert.Equal(0,inner.Calls);}
    [Fact]public async Task GuardCancellationNeverWritesOrCallsTheAdapter()
    {using var c=new CancellationTokenSource();c.Cancel();var journal=new FakeJournal(_=>new(UpdateJournalState.Clear,[],"Clear"));var inner=new Adapter(_=>throw new InvalidOperationException());await Assert.ThrowsAsync<OperationCanceledException>(()=>new JournaledUpdatePlanAdapter(inner,journal).PreparePlanAsync(Request(),c.Token));Assert.Equal(0,inner.Calls);Assert.Equal(0,journal.Writes);}
    [Fact]public async Task PendingAttemptNeverExpiresAfterClockAdvances()
    {var id=await Begin();var later=new FileUpdateAttemptJournal(Root,new LaterClock());var result=await later.ReadAsync(default);Assert.Equal(UpdateJournalState.NeedsReconciliation,result.State);Assert.Equal(id,Assert.Single(result.Attempts).Id);}
    private sealed class LaterClock:TimeProvider{public override DateTimeOffset GetUtcNow()=>Now.AddDays(30);}
    [Fact]public async Task ConcurrentBeginsRecordExactlyOneAttempt()
    {var r=Request();var results=await Task.WhenAll(Journal.BeginAsync(r,Target(r),default),Journal.BeginAsync(r,Target(r),default));Assert.Single(results,x=>x.Recorded);Assert.Single((await Journal.ReadAsync(default)).Attempts);}
    [Fact]public async Task ReturnedCollectionsAndNestedOriginalRemainFrozen()
    {await Begin();var result=await Journal.ReadAsync(default);var attempt=Assert.Single(result.Attempts);Assert.Throws<NotSupportedException>(()=>((IList<UpdateJournalAttempt>)result.Attempts).Clear());Assert.Throws<NotSupportedException>(()=>((IList<string>)attempt.Original.Origins).Add("mutation"));Assert.Throws<NotSupportedException>(()=>((IList<string?>)attempt.Original.ObservedVersions).Add("9.0"));}
    [Theory][InlineData("id")][InlineData("future")][InlineData("before-start")][InlineData("schema")]
    public async Task InvalidTerminalRecordCannotEraseBeginEvidence(string field)
    {var id=await Begin();await Journal.RecordTerminalObservationAsync(id,default);var lines=File.ReadAllLines(FilePath);var end=JsonNode.Parse(lines[1])!;switch(field){case "id":end["Id"]=Guid.NewGuid();break;case "future":end["At"]=Now.AddDays(1).ToString("O");break;case "before-start":end["At"]=Now.AddDays(-1).ToString("O");break;case "schema":end["Schema"]=99;break;}await File.WriteAllTextAsync(FilePath,lines[0]+"\n"+end.ToJsonString()+"\n");Assert.Equal(UpdateJournalState.Unavailable,(await Journal.ReadAsync(default)).State);}
    [Theory][InlineData("scoop",UpdateAdapterKind.Scoop)][InlineData("chocolatey",UpdateAdapterKind.Chocolatey)][InlineData("vendor",UpdateAdapterKind.Vendor)]
    public async Task EveryManagerKindUsesTheSameJournalGate(string id,UpdateAdapterKind kind)
    {var journal=new FakeJournal(_=>new(UpdateJournalState.NeedsReconciliation,[],"Pending"));var inner=new Adapter(_=>throw new InvalidOperationException(),id,kind);var wrapped=new JournaledUpdatePlanAdapter(inner,journal);Assert.Equal(id,wrapped.Id);Assert.Equal(kind,wrapped.Kind);Assert.Equal(UpdatePlanProbeState.Indeterminate,(await wrapped.PreparePlanAsync(Request(),default)).State);Assert.Equal(0,inner.Calls);}
    [Fact]public async Task JunctionRootIsRejectedWithoutWritingToItsTarget()
    {
        Directory.CreateDirectory(directory);var target=Path.Combine(directory,"other");Directory.CreateDirectory(target);
        var start=new System.Diagnostics.ProcessStartInfo("cmd.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var argument in new[]{"/c","mklink","/J",Root,target})start.ArgumentList.Add(argument);
        using(var process=System.Diagnostics.Process.Start(start)!){await process.WaitForExitAsync();Assert.Equal(0,process.ExitCode);}
        try{Assert.Equal(UpdateJournalState.Unavailable,(await Journal.ReadAsync(default)).State);var r=Request();Assert.False((await Journal.BeginAsync(r,Target(r),default)).Recorded);Assert.False(File.Exists(Path.Combine(target,FileUpdateAttemptJournal.FileName)));}
        finally{if(Directory.Exists(Root))Directory.Delete(Root);}
    }
    [Theory][InlineData("//fixture.invalid/share/data")][InlineData(@"/ixture.invalid/share/data")][InlineData(@"\/fixture.invalid/share/data")][InlineData(@"\fixture.invalid/share/data")]
    public void CanonicalNetworkRootsAreRejectedBeforeAnyFilesystemAccess(string root)
    {Assert.Throws<IOException>(()=>JournalFileAccess.NormalizeLocalRoot(root));}
    [Fact]public async Task RootLeasePreventsReplacementAndLeavesOtherDirectoryUntouched()
    {
        Directory.CreateDirectory(Root);var moved=Path.Combine(directory,"moved");var other=Path.Combine(directory,"other");Directory.CreateDirectory(other);var linked=false;
        try
        {
            using var lease=JournalFileAccess.AcquireRoot(Root,false);var blocked=false;
            try{Directory.Move(Root,moved);}catch(IOException){blocked=true;}
            if(!blocked)
            {
                await MakeJunction(Root,other);linked=true;
                try{using var file=JournalFileAccess.Open(lease,true,true);}catch(IOException){}
            }
            Assert.Empty(Directory.EnumerateFileSystemEntries(other));Assert.True(blocked,"The root must stay anchored until the operation completes.");
        }
        finally{if(linked)Directory.Delete(Root);if(Directory.Exists(moved))Directory.Move(moved,Root);}
    }
    [Fact]public void RootLeasePreventsAncestorReplacement()
    {
        var nested=Path.Combine(Root,"nested");Directory.CreateDirectory(nested);var moved=Path.Combine(directory,"moved");
        try{using var lease=JournalFileAccess.AcquireRoot(nested,false);Assert.Throws<IOException>(()=>Directory.Move(Root,moved));}
        finally{if(Directory.Exists(moved))Directory.Move(moved,Root);}
    }
    private static async Task MakeJunction(string link,string target)
    {
        var start=new System.Diagnostics.ProcessStartInfo("cmd.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var argument in new[]{"/c","mklink","/J",link,target})start.ArgumentList.Add(argument);
        using var process=System.Diagnostics.Process.Start(start)!;await process.WaitForExitAsync();Assert.Equal(0,process.ExitCode);
    }
    public void Dispose(){var full=Path.GetFullPath(directory);var temp=Path.GetFullPath(Path.GetTempPath());if(!full.StartsWith(temp,StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(full).StartsWith("Upracadabra-journal-",StringComparison.Ordinal))throw new InvalidOperationException("Unsafe fixture cleanup.");if(Directory.Exists(full))Directory.Delete(full,true);}
}
