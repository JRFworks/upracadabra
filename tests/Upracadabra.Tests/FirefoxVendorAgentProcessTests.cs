using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public class FirefoxVendorAgentProcessTests
{
    private const string Root=@"C:\Program Files\Mozilla Firefox";
    private const string Image=Root+@"\firefox.exe";
    private const string Id="308046B0AF4A39CB";
    private static FirefoxInstallationProof Proof(int choice=1)=>FirefoxVendorTests.App().FirefoxInstallation! with{RegisterDefaultAgent=choice};
    private static string Agent(string arguments="register-task "+Id)=>"\""+Image+"\" --backgroundtask defaultagent "+arguments;
    private static void Check(FirefoxInstallationProof? proof,string command,bool? owned=true,bool duringInstall=true)
        =>FirefoxProcessGuard.RequireClosed(Root,[new(Image,owned,command)],duringInstall,proof);
    [Fact]public void ObservedRegistrationOneAllowsExactOwnedDefaultAgentRegistration()=>Check(Proof(),Agent());
    [Theory][InlineData(0)][InlineData(1)]
    public void ObservedRegistrationZeroAndOneBothAllowTheInstallTask(int choice)=>Check(Proof(choice),"\""+Image+"\" --backgroundtask install");
    [Theory][InlineData(null)][InlineData(0)][InlineData(2)]
    public void MissingReviewOrDifferentChoiceCannotAllowRegistration(int? choice)
        =>Assert.Throws<InvalidOperationException>(()=>Check(choice is null?null:Proof(choice.Value),Agent()));
    [Theory]
    [InlineData("register-task")][InlineData("register-task ")][InlineData("register-task 0000000000000000")]
    [InlineData("register-task 308046B0AF4A39CB extra")][InlineData("register-task \"308046B0AF4A39CB\"")]
    [InlineData("do-task 308046B0AF4A39CB")][InlineData("update-task 308046B0AF4A39CB")][InlineData("uninstall 308046B0AF4A39CB")]
    public void UnreviewedIdsAndOtherAgentCommandsAreRejected(string arguments)
        =>Assert.Throws<InvalidOperationException>(()=>Check(Proof(),Agent(arguments)));
    [Theory][InlineData(false)][InlineData(null)]
    public void ExactRegistrationTextCannotGrantOwnership(bool? owned)=>Assert.Throws<InvalidOperationException>(()=>Check(Proof(),Agent(),owned));
    [Fact]public void RegistrationIsNotAllowedBeforeOrAfterTheActiveJob()=>Assert.Throws<InvalidOperationException>(()=>Check(Proof(),Agent(),duringInstall:false));
    [Fact]public void WrongReviewedRootCannotAuthorizeTheSameCommand()=>Assert.Throws<InvalidOperationException>(()=>Check(Proof() with{Root=@"C:\Program Files\Other"},Agent()));
    [Fact]public void WrongReviewedIdCannotAuthorizeTheSameCommand()=>Assert.Throws<InvalidOperationException>(()=>Check(Proof() with{AgentId="0000000000000000"},Agent()));
    [Fact]public void InteractiveStartupIsNeverAnInstallerPurpose()=>Assert.Throws<InvalidOperationException>(()=>Check(Proof(),"\""+Image+"\" -first-startup"));
    [Fact]public void ProxyEncodingQuotesOnlyImagesThatNeedQuoting()
    {
        var proof=Proof() with{Root=@"C:\Programs\Firefox"};var image=Path.Combine(proof.Root,"firefox.exe");
        FirefoxProcessGuard.RequireClosed(proof.Root,[new(image,true,image+" --backgroundtask defaultagent register-task "+Id)],true,proof);
    }
    [Theory][InlineData("expected")][InlineData("wrong-id")][InlineData("external")][InlineData("unknown")][InlineData("wrong-successor")]
    public async Task ProductionChainDrainsBothReviewedTasksBeforeExactSuccessor(string fault)
    {
        var review=await FirefoxVendorExecutionTests.ReviewAsync();var proof=review.Row.Installed.FirefoxInstallation!;var successor=FirefoxVendorExecutionTests.Successor(review);
        var monitor=new FirefoxInstallMonitor();var step=0;var successorChecks=0;
        FirefoxProcessObservation[][] frames=
        [
            [new(Image,fault=="external"?false:fault=="unknown"?null:true,Agent(fault=="wrong-id"?"register-task 0000000000000000":"register-task "+proof.AgentId))],
            [new(Image,true,"\""+Image+"\" --backgroundtask install")],[]
        ];
        var observed=Enumerable.Range(0,3).Select(_=>new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var release=Enumerable.Range(0,2).Select(_=>new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var draining=OwnedVendorInstaller.DrainAsync(()=>
        {
            monitor.Observe(()=>FirefoxProcessGuard.RequireClosed(proof.Root,frames[step],true,proof));observed[step].SetResult();
        },()=>step<2?1u:0u,()=>0u,()=>release[step].Task);
        for(var i=0;i<2;i++)
        {
            await observed[i].Task.WaitAsync(TimeSpan.FromSeconds(3));Assert.False(draining.IsCompleted);Assert.Equal(0,successorChecks);
            step=i+1;release[i].SetResult();
        }
        var code=await draining.WaitAsync(TimeSpan.FromSeconds(3));
        var verified=monitor.CanVerifySuccess(code,()=>
        {
            successorChecks++;return FirefoxSuccessorPolicy.Verify(review,new InventorySnapshot([successor.App],[],DateTimeOffset.UtcNow),successor.App,
                fault=="wrong-successor"?successor.Proof with{Version="157.0"}:successor.Proof);
        });
        Assert.Equal(fault=="expected",verified);Assert.Equal(fault is "expected" or "wrong-successor"?1:0,successorChecks);
    }
}
