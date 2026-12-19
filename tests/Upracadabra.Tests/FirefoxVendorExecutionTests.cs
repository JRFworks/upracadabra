using System.Net;
using System.Security.Cryptography;
using System.Text;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class FirefoxVendorExecutionTests
{
    internal static readonly byte[] Bytes=Encoding.UTF8.GetBytes("inert data: never executable");
    internal sealed class Http:HttpMessageHandler
    {
        public string Version="158.0",Fault="";public List<(string Method,string Url)> Requests=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();Requests.Add((request.Method.Method,request.RequestUri!.AbsoluteUri));
            var url=request.RequestUri!.AbsoluteUri;
            byte[] content=url==FirefoxVendorMetadata.VersionsUrl?Encoding.UTF8.GetBytes("{\"LATEST_FIREFOX_VERSION\":\""+Version+"\"}")
                :url.EndsWith("/SHA512SUMS",StringComparison.Ordinal)?Encoding.UTF8.GetBytes(Convert.ToHexString(SHA512.HashData(Bytes))+"  "+FirefoxVendorPolicy.ArtifactPath(Version)+"\n") :Bytes;
            if(Fault=="duplicate"&&url.EndsWith("/SHA512SUMS",StringComparison.Ordinal))content=content.Concat(content).ToArray();
            if(Fault=="malformed"&&url==FirefoxVendorMetadata.VersionsUrl)content=Encoding.UTF8.GetBytes("{\"LATEST_FIREFOX_VERSION\":\"158.0\",\"LATEST_FIREFOX_VERSION\":\"158.0\"}");
            var response=new HttpResponseMessage(Fault=="redirect"?HttpStatusCode.Redirect:HttpStatusCode.OK){RequestMessage=request,Content=new ByteArrayContent(content)};
            if(request.Method==HttpMethod.Head)response.Content.Headers.ContentLength=Fault=="oversized"?FirefoxVendorPolicy.MaximumInstaller+1:Bytes.Length;
            if(Fault=="wrongorigin")response.RequestMessage=new(HttpMethod.Get,"https://evil.test/installer.exe");
            if(Fault=="encoding")response.Content.Headers.ContentEncoding.Add("gzip");
            if(Fault=="size"&&url.EndsWith(".exe",StringComparison.Ordinal))response.Content.Headers.ContentLength=Bytes.Length+1;
            return Task.FromResult(response);
        }
    }
    internal sealed class Environment:IFirefoxVendorEnvironment
    {
        public FirefoxInstallationProof Proof=FirefoxVendorTests.App().FirefoxInstallation!;public bool Open;public int Executions;
        public Func<Task<AppUpdateResult>>? Execute;public TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<FirefoxInstallationProof> ReadAsync(InstalledApp app,CancellationToken ct){ct.ThrowIfCancellationRequested();return Task.FromResult(Proof);}
        public void RequireClosed(string root){if(Open)throw new InvalidOperationException("Close Firefox first.");}
        public async Task<AppUpdateResult> ExecuteAsync(AppUpdateReview review,FirefoxVendorMetadata metadata,IProgress<AppUpdateProgress> progress,CancellationToken ct)
        {ct.ThrowIfCancellationRequested();Executions++;Started.TrySetResult();progress.Report(new(AppUpdatePhase.Installing));return Execute is null?new(true,"Inert verified","Ok"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted}:await Execute();}
    }
    internal sealed class Sink:IProgress<AppUpdateProgress>{public void Report(AppUpdateProgress value){}}
    internal static AppRow Row()
    {
        var a=FirefoxVendorTests.App();var now=DateTimeOffset.UtcNow;var obs=FirefoxVendorTests.Observation(a,now);
        var native=new CatalogResult(MatchConfidence.High,CheckOutcome.Success,new(ManifestResolver.PublicSourceId,"Mozilla.Firefox","157.0.1","","unknown","exe",null),VersionRelation.Greater,now,"") {DisplayLatest=obs,Observations=[obs]};
        return new(a,native with{VendorTarget=FirefoxVendorPolicy.Select(a,native,[obs],now)},AppStatus.UpdateAvailable,false);
    }
    internal static FirefoxVendorMetadata Metadata(Http http)=>new(new HttpClient(http));
    internal static async Task<AppUpdateReview> ReviewAsync()
    {var backend=new FirefoxVendorBackend(new Environment(),Metadata(new Http()));return Authorize(backend,await backend.PrepareAsync(Row(),null,default));}
    internal static DisplayedEffectsConsent Choice(AppUpdateReview review)=>new(review,MaterialEffectsPolicy.Digest(review));
    internal static AppUpdateReview Authorize(IMaterialEffectsGrantIssuer backend,AppUpdateReview review)=>backend.AuthorizeEffects(review,MaterialEffectsPolicy.Grant(review,Choice(review),Guid.NewGuid(),review.Fingerprint));
    private sealed class Session(ConfirmedUpdateBatch confirmed,FirefoxVendorBackend backend):IElevatedUpdateSession
    {public Task<AppUpdateResult> ApplyAsync(string fingerprint,IProgress<AppUpdateProgress> progress,CancellationToken ct)=>backend.ApplyAuthorizedAsync(confirmed.Claim(fingerprint),progress,ct);public ValueTask DisposeAsync()=>ValueTask.CompletedTask;}
    private static string Temp()=>Path.Combine(Path.GetTempPath(),"Upracadabra-firefox-inert-"+Guid.NewGuid().ToString("N"));

    [Fact]public async Task PrepareUsesOnlyMetadataAndHeadAndShowsActualExecutable158()
    {
        var http=new Http();var environment=new Environment();var review=await new FirefoxVendorBackend(environment,Metadata(http)).PrepareAsync(Row(),null,default);
        Assert.Equal(0,environment.Executions);Assert.DoesNotContain(http.Requests,x=>x.Method=="GET"&&x.Url.EndsWith(".exe",StringComparison.Ordinal));
        Assert.Equal("158.0",SelectedExecutionTarget.For(review.Row)!.Version);Assert.Equal("158.0",RowPresentation.AvailableVersion(review.Row));Assert.Equal("Update",RowPresentation.NativeActionLabel(review.Row));Assert.Equal("",RowPresentation.SecondaryVersion(review.Row));Assert.False(RowPresentation.IsIndependentReference(review.Row));
        Assert.Contains("silently",RowPresentation.ReviewDetails(review));Assert.Contains("current schedule and other task customizations may be replaced",RowPresentation.ReviewDetails(review));Assert.Null(review.Row.Installed.Channel);Assert.Null(review.Row.Catalog.NativeTargetProof);Assert.Null(review.Row.Catalog.NativeBinding);
    }
    [Theory][InlineData("redirect")][InlineData("wrongorigin")][InlineData("oversized")][InlineData("duplicate")][InlineData("malformed")][InlineData("encoding")]
    public async Task MetadataRejectsUnreviewedResponses(string fault)
    {var http=new Http{Fault=fault};await Assert.ThrowsAnyAsync<Exception>(()=>new FirefoxVendorBackend(new Environment(),Metadata(http)).PrepareAsync(Row(),null,default));}
    [Fact]public async Task TargetChangeCannotSilentlySwap159ForReviewed158()
    {var http=new Http{Version="159.0"};await Assert.ThrowsAsync<InvalidOperationException>(()=>new FirefoxVendorBackend(new Environment(),Metadata(http)).PrepareAsync(Row(),null,default));}
    [Theory][InlineData("size")][InlineData("hash")][InlineData("truncated")][InlineData("oversized")][InlineData("url")][InlineData("credentials")]
    public async Task DownloadRejectsWrongBytesAndLocations(string fault)
    {
        var review=await ReviewAsync();var receipt=review.VendorReceipt!;var http=new Http();
        receipt=fault switch{"hash"=>receipt with{Sha512=new string('A',128)},"truncated"=>receipt with{Size=receipt.Size+1},"oversized"=>receipt with{Size=receipt.Size-1},"url"=>receipt with{Url="https://evil.test/setup.exe"},"credentials"=>receipt with{Url=receipt.Url.Replace("https://","https://user@",StringComparison.Ordinal)},_=>receipt};
        if(fault=="size")http.Fault="size";using var output=new MemoryStream();await Assert.ThrowsAsync<InvalidOperationException>(()=>Metadata(http).DownloadAsync(receipt,output,new Sink(),default));
    }
    [Fact]public async Task DownloadValidatesOfficialChecksumAndExactSizeUsingOnlyInertBytes()
    {var receipt=(await ReviewAsync()).VendorReceipt!;using var output=new MemoryStream();await Metadata(new Http()).DownloadAsync(receipt,output,new Sink(),default);Assert.Equal(Bytes,output.ToArray());}
    [Theory][InlineData("settings")][InlineData("path")][InlineData("arch")][InlineData("locale")][InlineData("signature")][InlineData("channel")]
    public async Task ChangedPhysicalProofBeforePrepareFailsClosed(string change)
    {
        var env=new Environment();env.Proof=change switch{"settings"=>env.Proof with{SettingsFingerprint=new('B',64)},"path"=>env.Proof with{Root=@"C:\Program Files\Other"},"arch"=>env.Proof with{Architecture="x86"},"locale"=>env.Proof with{Locale="de"},"signature"=>env.Proof with{ExecutableSha256=new('B',64)},_=>env.Proof with{ChannelSha256=new('B',64)}};
        await Assert.ThrowsAsync<InvalidOperationException>(()=>new FirefoxVendorBackend(env,Metadata(new Http())).PrepareAsync(Row(),null,default));Assert.Equal(0,env.Executions);
    }
    [Theory][InlineData("receipt")][InlineData("mode")][InlineData("recipe")][InlineData("terms")][InlineData("target")][InlineData("source")]
    public async Task FrozenHelperBatchRejectsChangedVendorAuthority(string change)
    {
        var review=await ReviewAsync();var changed=change switch{"receipt"=>review with{VendorReceipt=null},"mode"=>review with{SelectionMode=NativeSelectionMode.NativeInstalledAwareV1},"recipe"=>review with{VendorReceipt=review.VendorReceipt! with{Recipe="/S"}},"terms"=>review with{PackageAgreements=[new("Changed","Unaccepted","https://example.test")]},"target"=>review with{Row=review.Row with{Catalog=review.Row.Catalog with{VendorTarget=review.Row.Catalog.VendorTarget! with{Version="159.0"}}}},_=>review with{Publisher="Other"}};
        Assert.Throws<InvalidOperationException>(()=>new ConfirmedUpdateBatch([changed]));var batch=new ConfirmedUpdateBatch([review]);Assert.Throws<InvalidOperationException>(()=>batch.Claim(changed.Fingerprint));Assert.Equal(review.Fingerprint,batch.Claim(review.Fingerprint).Fingerprint);
    }
    [Fact]public async Task NativeAndVendorSelectionsRemainDistinctSequentialBatchMembers()
    {var vendor=await ReviewAsync();var native=BatchElevationTests.Review();var batch=new ConfirmedUpdateBatch([native,vendor]);Assert.Equal(NativeSelectionMode.NativeInstalledAwareV1,batch.Claim(native.Fingerprint).SelectionMode);Assert.Equal(NativeSelectionMode.FirefoxVendorReleaseV1,batch.Claim(vendor.Fingerprint).SelectionMode);Assert.Throws<InvalidOperationException>(()=>batch.Claim(native.Fingerprint));}
    [Fact]public async Task ChangedSettingsBetweenReviewAndApplyHaveNoAttemptOrMutation()
    {
        var root=Temp();var journal=new FileUpdateAttemptJournal(root);var env=new Environment();var backend=new FirefoxVendorBackend(env,Metadata(new Http()),new(journal));var review=await backend.PrepareAsync(Row(),null,default);
        review=Authorize(backend,review);MaterialEffectsPolicy.RequireGrant(review);
        env.Proof=env.Proof with{SettingsFingerprint=new('B',64)};var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>backend.ApplyAsync(review,new Sink(),default));Assert.Equal("Original Firefox proof changed.",error.Message);Assert.Equal(UpdateJournalState.Clear,(await journal.ReadAsync(default)).State);Assert.Equal(0,env.Executions);
    }
    [Fact]public async Task UacRefusalArchivesOnlyNoMutationAttempt()
    {
        var root=Temp();var journal=new FileUpdateAttemptJournal(root);var backend=new FirefoxVendorBackend(new Environment(),Metadata(new Http()),new(journal),reviews=>new(new(reviews),(_,_)=>throw new ElevationLaunchRefusedException()));
        var coordinator=new AppUpdateCoordinator(new AppUpdateBackendRouter([new(FirefoxVendorPolicy.Adapter,FirefoxVendorPolicy.Source,backend)]));var review=await coordinator.PrepareAsync(Row(),null,default);var result=await coordinator.ConfirmAsync(review,review.Fingerprint,new Sink(),default,Choice(review));
        Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.False(result.VerifiedUpdated);Assert.False(result.ReconciliationRequired);Assert.Equal(UpdateJournalState.Clear,(await journal.ReadAsync(default)).State);Assert.Single(Directory.GetFiles(root,"completed-*.jsonl"));
    }
    [Fact]public async Task JournalBeginsBeforeExecutorAndExactSuccessArchives()
    {
        var journal=new FileUpdateAttemptJournal(Temp());var env=new Environment();var http=new Http();FirefoxVendorBackend? backend=null;
        env.Execute=async()=>{var attempt=Assert.Single((await journal.ReadAsync(default)).Attempts);Assert.Null(attempt.TerminalAt);Assert.Equal(UpdateExecutionAuthority.VendorSameInstallation,attempt.Target.ExecutionAuthority);return new(true,"Inert verified","Ok");};
        backend=new(env,Metadata(http),new(journal),reviews=>new(new(reviews),(batch,_)=>Task.FromResult<IElevatedUpdateSession>(new Session(new(batch.Reviews,batch.ConfirmedAt,batch.Id),backend!))));
        var coordinator=new AppUpdateCoordinator(new AppUpdateBackendRouter([new(FirefoxVendorPolicy.Adapter,FirefoxVendorPolicy.Source,backend)]));var review=await coordinator.PrepareAsync(Row(),null,default);var result=await coordinator.ConfirmAsync(review,review.Fingerprint,new Sink(),default,Choice(review));
        Assert.True(result.VerifiedUpdated);Assert.Equal(1,env.Executions);Assert.Equal(UpdateJournalState.Clear,(await journal.ReadAsync(default)).State);
    }
    [Fact]public async Task CancellationAfterStartDrainsBeforeFinalizingAttempt()
    {
        var journal=new FileUpdateAttemptJournal(Temp());var env=new Environment();var done=new TaskCompletionSource<AppUpdateResult>(TaskCreationOptions.RunContinuationsAsynchronously);env.Execute=()=>done.Task;FirefoxVendorBackend? backend=null;
        backend=new(env,Metadata(new Http()),new(journal),reviews=>new(new(reviews),(batch,_)=>Task.FromResult<IElevatedUpdateSession>(new Session(new(batch.Reviews,batch.ConfirmedAt,batch.Id),backend!))));var coordinator=new AppUpdateCoordinator(backend);var review=await coordinator.PrepareAsync(Row(),null,default);using var cancel=new CancellationTokenSource();var running=coordinator.ConfirmAsync(review,review.Fingerprint,new Sink(),cancel.Token,Choice(review));
        await env.Started.Task;cancel.Cancel();Assert.False(running.IsCompleted);Assert.Null(Assert.Single((await journal.ReadAsync(default)).Attempts).TerminalAt);
        done.SetResult(new(false,"Inert incomplete","InstallError",InstallerCode:7){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted});var result=await running;Assert.False(result.VerifiedUpdated);Assert.True(result.ReconciliationRequired);Assert.Equal(7u,result.InstallerCode);Assert.Single((await journal.ReadAsync(default)).Attempts);
    }
    [Fact]public async Task CancellationBeforeLaunchCannotInvokeExecutor()
    {
        var env=new Environment();var journal=new FileUpdateAttemptJournal(Temp());var backend=new FirefoxVendorBackend(env,Metadata(new Http()),new(journal));var review=Authorize(backend,await backend.PrepareAsync(Row(),null,default));using var cancel=new CancellationTokenSource();cancel.Cancel();var result=await backend.ApplyAsync(review,new Sink(),cancel.Token);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.Equal(0,env.Executions);
    }
    [Fact]public async Task DisconnectAfterPossibleMutationKeepsUncertainDurableAttempt()
    {
        var journal=new FileUpdateAttemptJournal(Temp());var review=await ReviewAsync();var record=FirefoxVendorBackend.CreateAttemptRecord(review);var result=await new UpdateAttemptCoordinator(journal).ExecuteAsync(record.Request,record.Target,()=>throw new IOException("Inert helper disconnect"),default);
        Assert.True(result.ReconciliationRequired);Assert.Equal(UpdateCompletionEvidence.Unknown,Assert.Single((await journal.ReadAsync(default)).Attempts).CompletionEvidence);
    }
    [Fact]public async Task ChangedUninstallKeyAtSamePhysicalRootCannotEscapeHold()
    {
        var review=await ReviewAsync();var record=FirefoxVendorBackend.CreateAttemptRecord(review);var current=Successor(review).App;
        var attempt=new UpdateJournalAttempt(Guid.NewGuid(),review.Row.Installed,record.Target,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,UpdateCompletionEvidence.NativeOperationCompleted);
        Assert.False(UpdateAttemptScopePolicy.Assess(new(UpdateJournalState.NeedsReconciliation,[attempt],"Inert"),current).CanStart);
    }
    internal static (InstalledApp App,FirefoxInstallationProof Proof) Successor(AppUpdateReview review)
    {
        var app=review.Row.Installed with{Identity="new-arp-key",InstalledVersion="158.0",ProductCode=null,FirefoxInstallation=null,IdentityEvidence=[review.Row.Installed.IdentityEvidence[0] with{Key="Mozilla Firefox 158.0 (x64 en-US)",Version="158.0"}]};
        var proof=review.Row.Installed.FirefoxInstallation! with{OriginalFingerprint=UpdatePlanningRequest.Fingerprint(app),Version="158.0",ExecutableSha256=new('B',64),ExecutableIdentity="1:4",AgentTaskFingerprint=new('B',64)};return(app,proof);
    }
    [Fact]public async Task ExactPhysicalSuccessorAllowsChangedArpKeyAndAgentTrigger()
    {var review=await ReviewAsync();var successor=Successor(review);Assert.True(FirefoxSuccessorPolicy.Verify(review,new([successor.App],[],DateTimeOffset.UtcNow),successor.App,successor.Proof));}
    [Theory][InlineData("duplicate")][InlineData("root")][InlineData("version")][InlineData("locale")][InlineData("custom")][InlineData("directory")][InlineData("incomplete")]
    public async Task PostVerificationRejectsWrongOrIncompleteSuccessor(string fault)
    {
        var review=await ReviewAsync();var successor=Successor(review);var proof=fault switch{"root"=>successor.Proof with{Root=@"C:\Program Files\Other"},"version"=>successor.Proof with{Version="157.0"},"locale"=>successor.Proof with{Locale="de"},"custom"=>successor.Proof with{CustomFilesFingerprint=new('B',64)},"directory"=>successor.Proof with{DirectoryIdentity="1:other"},_=>successor.Proof};
        var inventory=new InventorySnapshot(fault=="duplicate"?[successor.App,review.Row.Installed]:[successor.App],fault=="incomplete"?["incomplete"]:[],DateTimeOffset.UtcNow);
        Assert.False(FirefoxSuccessorPolicy.Verify(review,inventory,successor.App,proof));
    }
}
