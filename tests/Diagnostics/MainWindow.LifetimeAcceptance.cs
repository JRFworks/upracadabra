using System.IO;
using System.Text.Json;
using System.Windows;
using Upracadabra.App.Updates;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
namespace Upracadabra.App;
public partial class MainWindow
{
    internal static void RunDetachedLifetimeDiagnostic(string directory)
    {
        Directory.CreateDirectory(directory);NativeWindowIdentity.SetProcess(true);
        var app=new App();app.InitializeComponent();using var lease=new OwnInstanceLease(directory);
        const string mutexName=@"Local\JRF.Upracadabra.DetachedLifetimeValidation";
        using var gate=new Mutex(false,mutexName);if(!gate.WaitOne(0))throw new InvalidOperationException("Lifetime QA is already running.");
        var backend=new HeldLifetimeBackend();var coordinator=new AppUpdateCoordinator(backend);
        var vm=new MainWindowViewModel(new RefreshCoordinator(new EmptyLifetimeInventory(),new UnusedLifetimeResolver()));
        var window=new MainWindow(vm,directory,null,CreateRefinementController(),presentationOnly:true);
        var completed=false;
        window.Loaded+=async(_,_)=>{
            try
            {
                var row=new AppRow(new("fixture","Lifetime fixture","Fixture","1.0","x64","user","",["Fixture"]){ProductCode="fixture",InstallerType="msi"},
                    new(MatchConfidence.High,CheckOutcome.Success,new(ManifestResolver.PublicSourceId,"Fixture.App","2.0","","x64","msi",null){Scope="user",IsApplicable=true},VersionRelation.Greater,DateTimeOffset.UtcNow,"fixture"),AppStatus.UpdateAvailable,false);
                var review=await coordinator.PrepareAsync(row,null,CancellationToken.None);
                var pending=coordinator.ConfirmAsync(review,review.Fingerprint,new LifetimeProgress(),CancellationToken.None);
                vm.SetAppUpdateBusy(true);app.HasThirdPartyUpdateInProgress=true;window.Close();
                await window.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                if(window.currentModal?.Heading!="Close the update monitor?"||!window.IsVisible)
                    throw new InvalidOperationException("Active close did not show the in-parent safe prompt.");
                window.currentModal.ConfirmButton.RaiseEvent(new(System.Windows.Controls.Button.ClickEvent));
                await window.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                await Task.Delay(150);
                var mutexHeld=await Task.Run(()=>{using var probe=new Mutex(false,mutexName);var acquired=probe.WaitOne(0);if(acquired)probe.ReleaseMutex();return !acquired;});
                var dataHeld=false;try{using var probe=new OwnInstanceLease(directory);}catch(IOException){dataHeld=true;}
                if(window.IsVisible||!coordinator.IsBusy || !mutexHeld || !dataHeld || app.ShutdownMode!=ShutdownMode.OnExplicitShutdown)
                    throw new InvalidOperationException("Closing the monitor released an active operation or instance/data gate.");
                backend.Completion.SetResult(new(false,"Fixture finished","Fixture"));await pending;
                window.monitorLifetime.NativeOperationCompleted();vm.SetAppUpdateBusy(false);app.HasThirdPartyUpdateInProgress=false;completed=true;
                File.WriteAllText(Path.Combine(directory,"detached-lifetime.json"),JsonSerializer.Serialize(new{Passed=true,ActualWpfMonitorClosed=true,ActualShutdownMode="OnExplicitShutdown",InstanceMutexStillHeld=mutexHeld,DataLeaseStillHeld=dataHeld,CoordinatorBusyUntilNativeTerminal=true,FakeApplyCalls=1,RealWinGetMutationCalls=0,NoProductionDataUsed=true},new JsonSerializerOptions{WriteIndented=true}));
            }
            catch(Exception error){File.WriteAllText(Path.Combine(directory,"detached-lifetime.json"),JsonSerializer.Serialize(new{Passed=false,Error=error.ToString(),RealWinGetMutationCalls=0}));}
            finally{app.Shutdown();}
        };
        app.Run(window);gate.ReleaseMutex();
        if(!completed && !File.Exists(Path.Combine(directory,"detached-lifetime.json")))
            File.WriteAllText(Path.Combine(directory,"detached-lifetime.json"),"{\"Passed\":false,\"Error\":\"WPF terminated before held native completion.\",\"RealWinGetMutationCalls\":0}");
    }
    private sealed class LifetimeProgress:IProgress<AppUpdateProgress>{public void Report(AppUpdateProgress value){}}
    private sealed class HeldLifetimeBackend:IAppUpdateBackend
    {
        public TaskCompletionSource<AppUpdateResult> Completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? terms,CancellationToken ct)=>Task.FromResult(new AppUpdateReview(row,"Fixture",[],[],false,DateTimeOffset.UtcNow));
        public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct){progress.Report(new(AppUpdatePhase.Installing));return Completion.Task;}
    }
    private sealed class EmptyLifetimeInventory:IInventoryReader{public Task<InventorySnapshot> ReadAsync(CancellationToken ct)=>Task.FromResult(new InventorySnapshot([],[],DateTimeOffset.UtcNow));}
    private sealed class UnusedLifetimeResolver:ICatalogResolver{public Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct)=>throw new InvalidOperationException("Lifetime QA must not scan.");}
}
