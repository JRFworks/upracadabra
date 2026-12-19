using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public class FirefoxVendorBoundaryTests
{
    private const string Root=@"C:\Program Files\Mozilla Firefox";
    private const string Image=Root+@"\firefox.exe";
    private const string Command="\""+Image+"\" --backgroundtask install";
    [Fact]public void InstallerOwnedBackgroundTaskDoesNotBecomeAnExternalBrowserRace()
        =>FirefoxProcessGuard.RequireClosed(Root,[new(Image,true,Command)],true);
    [Fact]public void InstallerOwnedAndExternalBrowserTogetherAreStillRejected()
        =>Assert.Throws<InvalidOperationException>(()=>FirefoxProcessGuard.RequireClosed(Root,[new(Image,true,Command),new(Image,false,Command)],true));
    [Theory][InlineData(false)][InlineData(null)]
    public void ExternalOrAmbiguousProcessOwnershipBlocksActiveInstall(bool? owned)
        =>Assert.Throws<InvalidOperationException>(()=>FirefoxProcessGuard.RequireClosed(Root,[new(Image,owned,Command)],true));
    [Fact]public void UnknownImageBlocksEvenWhenJobMembershipWasProven()
        =>Assert.Throws<InvalidOperationException>(()=>FirefoxProcessGuard.RequireClosed(Root,[new(null,true)],true));
    [Fact]public void PreflightAndPostflightRequireClosedWithoutInstallerExemption()
        =>Assert.Throws<InvalidOperationException>(()=>FirefoxProcessGuard.RequireClosed(Root,[new(Image,true,Command)],false));
    [Fact]public void OtherInstallationDoesNotBlockExactRoot()
        =>FirefoxProcessGuard.RequireClosed(Root,[new(@"C:\Program Files\Other Firefox\firefox.exe",false)],true);
    [Theory][InlineData(null)][InlineData("")][InlineData("--backgroundtask update")][InlineData("--backgroundtask install extra")][InlineData("--new-window")]
    public void UnexpectedOrUnreadableOwnedInvocationIsRejected(string? arguments)
        =>Assert.Throws<InvalidOperationException>(()=>FirefoxProcessGuard.RequireClosed(Root,[new(Image,true,arguments is null?null:"\""+Image+"\" "+arguments)],true));
    [Fact]public void ExpectedCommandTextCannotOverrideWrongOwnedImage()
        =>Assert.Throws<InvalidOperationException>(()=>FirefoxProcessGuard.RequireClosed(Root,[new(Root+@"\other.exe",true,Command)],true));
    [Fact]public void LiteralExactReleaseChannelIsAccepted()
        =>FirefoxCustomSettings.RequireReleaseChannel("// vendor\npref(\"app.update.channel\", \"release\");\n");
    [Theory]
    [InlineData("pref(\"verified.channel\", \"release\");")]
    [InlineData("pref(\"other.channel\", \"release\");")]
    [InlineData("pref(\"app.update.channel.extra\", \"release\");")]
    [InlineData("pref(\"APP.UPDATE.CHANNEL\", \"release\");")]
    [InlineData("pref(\"app.update.channel\", \"beta\");")]
    [InlineData("pref(\"app.update.channel\", \"esr\");")]
    [InlineData("")]
    [InlineData("// pref(\"app.update.channel\", \"release\");")]
    [InlineData("pref(\"app.update.channel\", getChannel());")]
    [InlineData("pref(\"app.update.channel\", \"release\"); pref(\"app.update.channel\", \"beta\");")]
    [InlineData("pref(\"app.update.channel\", \"release\"); pref(\"verified.channel\", \"release\");")]
    [InlineData("pref(\"app.update.channel\", \"release\"); pref(\"app.update.channel\", \"release\");")]
    public void WrongOrAmbiguousLiteralChannelCannotProveRelease(string text)
        =>Assert.Throws<InvalidOperationException>(()=>FirefoxCustomSettings.RequireReleaseChannel(text));
    [Fact]public void ChannelAdmissionDoesNotPermitCustomSettingsToChangeChannel()
        =>Assert.Throws<InvalidOperationException>(()=>FirefoxCustomSettings.RequireConfiguration("pref(\"app.update.channel\", \"release\");"));
    private sealed class Queries(SafeProcessHandle expectedProcess,SafeFileHandle expectedJob,bool? owned):IFirefoxProcessQueries
    {
        internal int CommandReads;
        public string? Image(SafeProcessHandle process){Assert.Same(expectedProcess,process);return ImagePath;}
        public string? ImagePath=FirefoxVendorBoundaryTests.Image;
        public bool? Owned(SafeProcessHandle process,SafeFileHandle job){Assert.Same(expectedProcess,process);Assert.Same(expectedJob,job);return owned;}
        public string? Command(SafeProcessHandle process){Assert.Same(expectedProcess,process);CommandReads++;return FirefoxVendorBoundaryTests.Command;}
    }
    [Theory][InlineData(true)][InlineData(false)][InlineData(null)]
    public void ObservationReadsPurposeOnlyForProvenJobMemberThroughTheSameHandle(bool? owned)
    {
        using var process=Process.GetCurrentProcess();using var job=CreateJobObject(IntPtr.Zero,null);Assert.False(job.IsInvalid);
        var handle=process.SafeHandle;var queries=new Queries(handle,job,owned);
        var observation=FirefoxProcessGuard.ObserveProcess(handle,job,queries);
        Assert.Equal(owned,observation.OwnedByInstaller);Assert.Equal(owned==true?1:0,queries.CommandReads);
        if(owned==true){Assert.True(observation.CommandLine==Command);FirefoxProcessGuard.RequireClosed(Root,[observation],true);}
        else{Assert.Null(observation.CommandLine);Assert.Throws<InvalidOperationException>(()=>FirefoxProcessGuard.RequireClosed(Root,[observation],true));}
    }
    [Fact]public void NativeReadOnlyObservationDoesNotConfuseAnotherJobOrReadExternalArguments()
    {
        using var process=Process.GetCurrentProcess();using var job=CreateJobObject(IntPtr.Zero,null);Assert.False(job.IsInvalid);
        var observation=FirefoxProcessGuard.ObserveProcess(process.SafeHandle,job);
        Assert.True(observation.ImagePath?.Equals(Environment.ProcessPath,StringComparison.OrdinalIgnoreCase));Assert.False(observation.OwnedByInstaller);Assert.Null(observation.CommandLine);
    }
    [Fact]public void MissingImageOrJobEvidenceCannotTriggerArgumentRead()
    {
        using var process=Process.GetCurrentProcess();using var invalidJob=new SafeFileHandle(IntPtr.Zero,false);
        var queries=new Queries(process.SafeHandle,invalidJob,true);
        Assert.Null(FirefoxProcessGuard.ObserveProcess(process.SafeHandle,invalidJob,queries).OwnedByInstaller);Assert.Equal(0,queries.CommandReads);
        queries.ImagePath=null;Assert.Null(FirefoxProcessGuard.ObserveProcess(process.SafeHandle,invalidJob,queries).ImagePath);Assert.Equal(0,queries.CommandReads);
    }
    [Theory][InlineData("expected")][InlineData("external")][InlineData("unexpected-owned")][InlineData("unknown")][InlineData("race-cleared")][InlineData("wrong-successor")][InlineData("exit-error")][InlineData("observation-error")]
    public async Task ProductionMonitorDrainsExpectedTaskAndRequiresExactSuccessor(string scenario)
    {
        var review=await FirefoxVendorExecutionTests.ReviewAsync();var successor=FirefoxVendorExecutionTests.Successor(review);
        var inventory=new Upracadabra.Core.Inventory.InventorySnapshot([successor.App],[],DateTimeOffset.UtcNow);
        var monitor=new FirefoxInstallMonitor();var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var ended=false;var checks=0;var observations=0;
        FirefoxProcessObservation[] current=[new(Image,true,Command)];
        var draining=OwnedVendorInstaller.DrainAsync(()=>monitor.Observe(()=>
        {
            observations++;
            if(ended&&scenario=="observation-error")throw new IOException("Inert read failure");
            FirefoxProcessGuard.RequireClosed(Root,current,true);
        }),()=>ended?0u:1u,()=>scenario=="exit-error"?7u:0u,()=>release.Task);
        Assert.False(draining.IsCompleted);Assert.Equal(1,observations);Assert.Equal(0,checks);
        current=scenario switch
        {
            "external"=>[new(Image,false,Command)],"unexpected-owned"=>[new(Image,true,"\""+Image+"\" --new-window")],
            "unknown"=>[new(Image,null,Command)],_=>[]
        };
        if(scenario=="race-cleared")monitor.Observe(()=>FirefoxProcessGuard.RequireClosed(Root,[new(Image,false,Command)],true));
        ended=true;release.SetResult();var code=await draining;Assert.Equal(2,observations);
        var verified=monitor.CanVerifySuccess(code,()=>
        {
            checks++;var proof=scenario=="wrong-successor"?successor.Proof with{Version="157.0"}:successor.Proof;
            return FirefoxSuccessorPolicy.Verify(review,inventory,successor.App,proof);
        });
        Assert.Equal(scenario=="expected",verified);Assert.Equal(scenario is "expected" or "wrong-successor"?1:0,checks);
    }
    [DllImport("kernel32.dll",EntryPoint="CreateJobObjectW",CharSet=CharSet.Unicode,SetLastError=true)]private static extern SafeFileHandle CreateJobObject(IntPtr security,string? name);
}
