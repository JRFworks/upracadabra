using Upracadabra.Core.AppUpdates;
namespace Upracadabra.App;
public partial class MainWindow
{
 private readonly System.Windows.Threading.DispatcherTimer dependencyTimer=new(){Interval=TimeSpan.FromSeconds(15)};
 private bool dependencyWindowClosed;
 private void InitializeDependencyReconciliation()
 {
  if(IsHarness||presentationOnly)return;
  viewModel.DependencyActivated+=OnDependencyActivated;
  dependencyTimer.Tick+=PollDependency;dependencyTimer.Start();
 }
 private async void PollDependency(object? sender,EventArgs args)
 {
  if(dependencyWindowClosed||viewModel.IsUpdatingApp||viewModel.RefreshOperationActive||viewModel.IsRefreshing||viewModel.HasUpdateCommand||ModalActive)return;
  try{await viewModel.CheckDependencyAsync();}catch(OperationCanceledException){}catch(Exception){/* Keep pending state; next bounded OS-only check retries. */}
 }
 private void OnDependencyActivated(IReadOnlyList<DependencyActivation> activations)
 {
  if(dependencyWindowClosed||lastBatchResult is null||viewModel.IsUpdatingApp)return;
  var prior=lastBatchResult;foreach(var activation in activations)lastBatchResult=DependencyResultReconciliation.Apply(lastBatchResult,activation);
  if(!ReferenceEquals(prior,lastBatchResult))PresentInlineResult(lastBatchResult);
 }
 private void StopDependencyReconciliation()
 {dependencyWindowClosed=true;dependencyTimer.Stop();viewModel.DependencyActivated-=OnDependencyActivated;viewModel.StopDependencyChecks();}
}
