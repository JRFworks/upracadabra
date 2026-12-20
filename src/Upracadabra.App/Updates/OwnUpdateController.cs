using Upracadabra.Core.Updates;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Upracadabra.App.Updates;

public sealed class OwnUpdateController(SelfUpdateService service,TimeProvider? timeProvider=null,
    Func<bool>? automaticChecksEnabled=null) : INotifyPropertyChanged,IDisposable
{
    private readonly TimeProvider clock=timeProvider??TimeProvider.System;
    private CancellationTokenSource? operation;
    private DateTimeOffset? lastAutomaticCheck;
    private string? dismissedVersion;
    public event PropertyChangedEventHandler? PropertyChanged;
    public SelfUpdateOffer? Offer { get; private set; }
    public bool IsBusy => operation is not null;
    private bool preparingInstaller;
    public bool BlocksOtherUpdates => preparingInstaller;
    public bool OfferVisible => Offer is not null && Offer.Version!=dismissedVersion;
    public string Message { get; private set; }="Upracadabra update status.";
    public int Progress { get; private set; }
    public bool CheckFailed { get; private set; }
    public bool InstallerHandoffStarted {get;private set;}

    public async Task CheckAsync(bool automatic=false,CancellationToken cancellationToken=default)
    {
        if (automatic && automaticChecksEnabled?.Invoke() == false) return;
        if(IsBusy || automatic && lastAutomaticCheck is { } last && clock.GetUtcNow()-last<TimeSpan.FromHours(24))return;
        lastAutomaticCheck=clock.GetUtcNow(); operation=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CheckFailed=false; InstallerHandoffStarted=false; Message="Checking for Upracadabra updates..."; Changed();
        try { Offer=await service.CheckAsync(operation.Token); Message=Offer is null ? "No newer Upracadabra release is available." : $"Upracadabra {Offer.Version} is available."; }
        catch(Exception error){Offer=null;CheckFailed=error is not OperationCanceledException;Message=error is OperationCanceledException?"Update check cancelled.":SelfUpdateFailureMessages.Explain(error);}
        finally{operation.Dispose();operation=null;Changed();}
    }

    public async Task InstallAsync(CancellationToken cancellationToken=default)
    {
        if(IsBusy || Offer is null)return;
        preparingInstaller=true; operation=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); Progress=0; InstallerHandoffStarted=false;
        Message="Downloading and verifying the installer. Cancel is available until the installer accepts handoff after Windows permission."; Changed();
        try { var result=await service.InstallAsync(Offer,new Progress<int>(value=>{Progress=value;Notify(nameof(Progress));}),operation.Token); InstallerHandoffStarted=result==InstallerHandoffResult.Started; if(InstallerHandoffStarted) { Offer=null; Message="Installer accepted handoff. Complete its wizard to install; Upracadabra will close."; } else Message="Installer handoff was cancelled before acceptance. Upracadabra remains open; choose Install update to retry."; }
        catch(Exception error){Message=SelfUpdateFailureMessages.Explain(error);}
        finally{operation.Dispose();operation=null;preparingInstaller=false;Changed();}
    }
    public void Later(){dismissedVersion=Offer?.Version;Notify(nameof(OfferVisible));}
    public void Cancel()=>operation?.Cancel();
    public void Dispose()=>Cancel();
    private void Changed(){foreach(var name in new[]{nameof(Offer),nameof(OfferVisible),nameof(IsBusy),nameof(Message),nameof(Progress),nameof(CheckFailed),nameof(InstallerHandoffStarted),nameof(BlocksOtherUpdates)})Notify(name);}
    private void Notify([CallerMemberName]string? name=null)=>PropertyChanged?.Invoke(this,new(name));
}
