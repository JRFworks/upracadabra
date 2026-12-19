using System.Buffers.Binary;
using Microsoft.Win32;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
using Raw=Upracadabra.Platform.Windows.AppUpdates.FirefoxInstallationReader.LauncherRegistryResult;
namespace Upracadabra.Tests;
public class FirefoxRawRegistryTests
{
    private const string Root=@"C:\Program Files\Mozilla Firefox";
    private static Raw Value(int value=1)
    {var data=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(data,value);return new(0,0,4,4,data);}
    [Fact]
    public void AmbiguousManagedNullCannotEstablishKnownAbsence()
        => Assert.Throws<InvalidOperationException>(()=>FirefoxInstallationReader.ParseLauncherTelemetry(null,null));
    [Theory][InlineData(2,0)][InlineData(3,0)][InlineData(0,2)]
    public void OnlyExplicitMissingKeyOrValueEstablishesAbsence(int open,int query)
        => Assert.Equal(FirefoxLauncherTelemetryState.Absent,FirefoxInstallationReader.ParseLauncherTelemetry(new Raw(open,query,0,0,[])));
    [Theory][InlineData(0,FirefoxLauncherTelemetryState.Disabled)][InlineData(1,FirefoxLauncherTelemetryState.Enabled)]
    public void SuccessfulExactDwordDecodesLittleEndian(int value,FirefoxLauncherTelemetryState expected)
        => Assert.Equal(expected,FirefoxInstallationReader.ParseLauncherTelemetry(Value(value)));
    [Theory][InlineData(5)][InlineData(6)][InlineData(13)][InlineData(234)][InlineData(-1)]
    public void OpenErrorsCannotBecomeAbsenceEvenWhenQueryResultSaysMissing(int status)
        => Assert.Throws<InvalidOperationException>(()=>FirefoxInstallationReader.ParseLauncherTelemetry(Value() with{OpenStatus=status,QueryStatus=2}));
    [Theory][InlineData(3)][InlineData(5)][InlineData(6)][InlineData(13)][InlineData(234)][InlineData(-1)]
    public void QueryErrorsIncludingMoreDataFailClosed(int status)
        => Assert.Throws<InvalidOperationException>(()=>FirefoxInstallationReader.ParseLauncherTelemetry(Value() with{QueryStatus=status}));
    [Theory][InlineData(0u)][InlineData(1u)][InlineData(2u)][InlineData(3u)][InlineData(5u)][InlineData(6u)][InlineData(7u)][InlineData(8u)][InlineData(9u)][InlineData(10u)][InlineData(11u)][InlineData(uint.MaxValue)]
    public void UnsupportedNativeTypesCannotBecomeAbsence(uint type)
        => Assert.Throws<InvalidOperationException>(()=>FirefoxInstallationReader.ParseLauncherTelemetry(Value() with{Type=type}));
    [Theory][InlineData(0u)][InlineData(1u)][InlineData(3u)][InlineData(5u)][InlineData(uint.MaxValue)]
    public void SuccessfulWrongByteCountFailsClosed(uint length)
        => Assert.Throws<InvalidOperationException>(()=>FirefoxInstallationReader.ParseLauncherTelemetry(Value() with{Length=length}));
    [Theory][InlineData(0)][InlineData(3)][InlineData(5)]
    public void InvalidAdapterBufferFailsClosed(int length)
        => Assert.Throws<InvalidOperationException>(()=>FirefoxInstallationReader.ParseLauncherTelemetry(Value() with{Data=new byte[length]}));
    [Theory][InlineData(2)][InlineData(-1)][InlineData(256)][InlineData(int.MaxValue)]
    public void OtherDwordDataFailsClosed(int value)
        => Assert.Throws<InvalidOperationException>(()=>FirefoxInstallationReader.ParseLauncherTelemetry(Value(value)));
    [Theory][InlineData("absent")][InlineData("disabled")][InlineData("enabled")]
    public void ProductionReaderQueriesBothViewsOfTheExactExecutableValue(string state)
    {
        var calls=new List<(RegistryView,string)>();var raw=state=="absent"?new Raw(0,2,0,0,[]):Value(state=="disabled"?0:1);
        var proof=FirefoxInstallationReader.ReadLauncherTelemetry(Root,(view,name)=>{calls.Add((view,name));return raw;});
        Assert.Equal(new[]{(RegistryView.Registry64,Path.Combine(Root,"firefox.exe")+"|Telemetry"),(RegistryView.Registry32,Path.Combine(Root,"firefox.exe")+"|Telemetry")},calls);
        Assert.Equal(FirefoxInstallationReader.ParseLauncherTelemetry(raw),proof.Registry64);Assert.Equal(proof.Registry64,proof.Registry32);
    }
    [Theory][InlineData("absent")][InlineData("disabled")]
    public void ProductionReaderRejectsConflictingViews(string other)
        => Assert.Throws<InvalidOperationException>(()=>FirefoxInstallationReader.ReadLauncherTelemetry(Root,(view,_)=>view==RegistryView.Registry64?Value():other=="absent"?new Raw(0,2,0,0,[]):Value(0)));
    private static Raw Fault(string fault)=>fault switch
    {
        "open-denied"=>Value() with{OpenStatus=5},"query-denied"=>Value() with{QueryStatus=5},
        "query-error"=>Value() with{QueryStatus=13},"more-data"=>Value() with{QueryStatus=234,Length=8},
        "type6"=>Value() with{Type=6},"type8"=>Value() with{Type=8},"type9"=>Value() with{Type=9},"type10"=>Value() with{Type=10},
        "unknown-type"=>Value() with{Type=uint.MaxValue},"short"=>Value() with{Length=3},"long"=>Value() with{Length=5},
        "data"=>Value(2),_=>throw new ArgumentException(fault)
    };
    public static IEnumerable<object[]> Faults=>new[]{"open-denied","query-denied","query-error","more-data","type6","type8","type9","type10","unknown-type","short","long","data"}.SelectMany(f=>new[]{new object[]{f,RegistryView.Registry64},new object[]{f,RegistryView.Registry32}});
    private sealed class Environment:IFirefoxVendorEnvironment
    {
        public string? FaultName;public RegistryView FaultView;public int Executions,Reads;
        public Task<FirefoxInstallationProof> ReadAsync(InstalledApp app,CancellationToken ct)
        {
            Reads++;var proof=FirefoxVendorTests.App().FirefoxInstallation!;
            return Task.FromResult(proof with{LauncherTelemetry=FirefoxInstallationReader.ReadLauncherTelemetry(proof.Root,(view,_)=>FaultName is not null&&view==FaultView?Fault(FaultName):Value())});
        }
        public void RequireClosed(string root){}
        public Task<AppUpdateResult> ExecuteAsync(AppUpdateReview review,FirefoxVendorMetadata metadata,IProgress<AppUpdateProgress> progress,CancellationToken ct)
        {Executions++;throw new InvalidOperationException("Inert test must never reach execution.");}
    }
    [Theory][MemberData(nameof(Faults))]
    public async Task InvalidRawEvidenceStopsPreparationBeforeAnyMetadata(string fault,RegistryView view)
    {
        var env=new Environment{FaultName=fault,FaultView=view};var http=new FirefoxVendorExecutionTests.Http();var backend=new FirefoxVendorBackend(env,FirefoxVendorExecutionTests.Metadata(http));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>backend.PrepareAsync(FirefoxVendorExecutionTests.Row(),null,default));
        Assert.Equal(1,env.Reads);Assert.Empty(http.Requests);Assert.Equal(0,env.Executions);
    }
    [Theory][MemberData(nameof(Faults))]
    public async Task ChangedRawEvidenceStopsRepreparationBeforeConfirmedScope(string fault,RegistryView view)
    {
        var env=new Environment();var http=new FirefoxVendorExecutionTests.Http();var scopes=0;
        var backend=new FirefoxVendorBackend(env,FirefoxVendorExecutionTests.Metadata(http),createElevationBatch:_=>{scopes++;throw new InvalidOperationException("No helper allowed.");});
        var coordinator=new AppUpdateCoordinator(backend);var review=await coordinator.PrepareAsync(FirefoxVendorExecutionTests.Row(),null,default);
        http.Requests.Clear();env.FaultName=fault;env.FaultView=view;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>coordinator.ConfirmAsync(review,review.Fingerprint,new FirefoxVendorExecutionTests.Sink(),default,FirefoxVendorExecutionTests.Choice(review)));
        Assert.Equal(2,env.Reads);Assert.Empty(http.Requests);Assert.Equal(0,scopes);Assert.Equal(0,env.Executions);
    }
    [Theory][MemberData(nameof(Faults))]
    public async Task ChangedRawEvidenceStopsHelperRevalidationBeforeMetadataOrExecutor(string fault,RegistryView view)
    {
        var env=new Environment();var http=new FirefoxVendorExecutionTests.Http();var backend=new FirefoxVendorBackend(env,FirefoxVendorExecutionTests.Metadata(http));
        var review=FirefoxVendorExecutionTests.Authorize(backend,await backend.PrepareAsync(FirefoxVendorExecutionTests.Row(),null,default));
        var batch=new ConfirmedUpdateBatch([review]);http.Requests.Clear();env.FaultName=fault;env.FaultView=view;
        var result=await backend.ApplyAuthorizedAsync(batch.Claim(review.Fingerprint),new FirefoxVendorExecutionTests.Sink(),default);
        Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.Equal("NotStarted",result.Status);
        Assert.Equal(2,env.Reads);Assert.Empty(http.Requests);Assert.Equal(0,env.Executions);
    }
}
