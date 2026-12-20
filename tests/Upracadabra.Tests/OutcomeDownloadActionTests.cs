using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
[Xunit.Collection("WPF update cards")]
public sealed class OutcomeDownloadActionTests
{
    private sealed class Clock(DateTimeOffset now):TimeProvider
    {
        public DateTimeOffset Now=now;
        public override DateTimeOffset GetUtcNow()=>Now;
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ActualResultAcquisitionLinkNamesBrowserAndRevalidatesDestinationOnClick(bool inDetails)=>Sta(()=>
    {
        var row=OwnerOutcomeFixtures.WrongCopy();var clock=new Clock(DateTimeOffset.UtcNow);
        var outcome=new BatchItemOutcome(row,BatchItemDisposition.Blocked,"Synthetic unavailable automatic update");
        var expected=new Uri("https://dotnet.microsoft.com/en-us/download/dotnet/8.0");
        Assert.Equal(expected,outcome.GetOfficialPage(clock.Now));
        var opened=new List<Uri>();var rechecks=0;
        var modal=ModalContent.Results(new([outcome],0,false),opened.Add,recheck:inDetails?_=>rechecks++:null,timeProvider:clock);
        var resultRow=Assert.Single(modal.Body.Children.OfType<UpdateAppCard>());
        resultRow.Disclosure.IsChecked=true;
        var links=resultRow.Options.Children.OfType<Button>().ToArray();
        Assert.Equal(inDetails?2:1,links.Length);
        var link=Assert.Single(links,b=>AutomationProperties.GetName(b).StartsWith("Open "));
        Assert.Equal("dotnet.microsoft.com ↗",Assert.IsType<TextBlock>(link.Content).Text);
        Assert.Equal(expected.AbsoluteUri, link.ToolTip);
        Assert.Equal($"Open dotnet.microsoft.com in your browser for {row.Installed.Name}",AutomationProperties.GetName(link));
        link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(expected,Assert.Single(opened));Assert.Equal(0,rechecks);
        clock.Now=clock.Now.AddDays(2);Assert.Null(outcome.GetOfficialPage(clock.Now));
        link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.Single(opened);Assert.Equal(0,rechecks);
    });
    private static void Sta(Action action)
    {
        Exception? error=null;var thread=new Thread(()=>{try{action();}catch(Exception caught){error=caught;}});
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
        if(error is not null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
