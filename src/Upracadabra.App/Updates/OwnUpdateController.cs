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
    internal string CurrentVersion => service.CurrentVersion;
    internal string? PublishedVersion { get; private set; }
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
        Offer=null; PublishedVersion=null;
        CheckFailed=false; InstallerHandoffStarted=false; Message="Checking for Upracadabra updates..."; Changed();
        try
        {
            Offer = await service.CheckAsync(operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            PublishedVersion = service.PublishedVersion;
            Message = Offer is not null ? $"Upracadabra {Offer.Version} is available."
                : PublishedVersion is null ? "No release published."
                : $"Latest stable release {PublishedVersion}";
        }
        catch(Exception error){Offer=null;CheckFailed=error is not OperationCanceledException;Message=error is OperationCanceledException?"Update check cancelled.":SelfUpdateFailureMessages.Explain(error);}
        finally{operation.Dispose();operation=null;Changed();}
    }

    public async Task InstallAsync(CancellationToken cancellationToken=default)
    {
        if(IsBusy || Offer is null)return;
        preparingInstaller=true; operation=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); Progress=0; InstallerHandoffStarted=false;
        Message = "Downloading and verifying Setup…"; Changed();
        try
        {
            var progress = new Progress<int>(value =>
            {
                if (!preparingInstaller) return;
                Progress = value;
                Notify(nameof(Progress));
            });
            var result = await service.InstallAsync(Offer, progress, operation.Token);
            InstallerHandoffStarted = result == InstallerHandoffResult.Started;
            if (InstallerHandoffStarted)
            {
                Offer = null;
                Message = "The installer is ready. Upracadabra will close.";
            }
            else Message = "Setup cancelled. Select Update to try again.";
        }
        catch(Exception error){Message=SelfUpdateFailureMessages.Explain(error);}
        finally{operation.Dispose();operation=null;preparingInstaller=false;Changed();}
    }
    public void Later(){dismissedVersion=Offer?.Version;Notify(nameof(OfferVisible));}
    public void Cancel()=>operation?.Cancel();
    public void Dispose()=>Cancel();
    private void Changed(){foreach(var name in new[]{nameof(Offer),nameof(PublishedVersion),nameof(OfferVisible),nameof(IsBusy),nameof(Message),nameof(Progress),nameof(CheckFailed),nameof(InstallerHandoffStarted),nameof(BlocksOtherUpdates)})Notify(name);}
    private void Notify([CallerMemberName]string? name=null)=>PropertyChanged?.Invoke(this,new(name));
}
