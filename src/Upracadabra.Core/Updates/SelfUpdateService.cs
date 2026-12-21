namespace Upracadabra.Core.Updates;
public sealed class SelfUpdateService(ISelfUpdateBackend backend, SelfUpdatePolicy policy, Func<bool> hasExclusiveInstance)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    public string CurrentVersion => policy.CurrentVersion;
    public string? PublishedVersion => checkedOffer?.Version ?? backend.PublishedVersion;
    private SelfUpdateOffer? checkedOffer;
    public async Task<SelfUpdateOffer?> CheckAsync(CancellationToken cancellationToken)
    {
        if (!await gate.WaitAsync(0, cancellationToken)) throw new InvalidOperationException("An update operation is already running.");
        try
        {
            checkedOffer = null; var offer = await backend.CheckAsync(cancellationToken); cancellationToken.ThrowIfCancellationRequested();
            if (offer is not null) policy.Validate(offer); return checkedOffer = offer;
        }
        finally { gate.Release(); }
    }
    public async Task<InstallerHandoffResult> InstallAsync(SelfUpdateOffer offer, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        if (!await gate.WaitAsync(0, cancellationToken)) throw new InvalidOperationException("An update operation is already running.");
        try
        {
            if (offer != checkedOffer) throw new InvalidOperationException("Check this release before choosing Install update.");
            policy.Validate(offer);
            if (!hasExclusiveInstance()) throw new InvalidOperationException("Close the other Upracadabra instance before installing.");
            await backend.DownloadAndValidateAsync(offer, progress, cancellationToken); cancellationToken.ThrowIfCancellationRequested();
            if (!hasExclusiveInstance()) throw new InvalidOperationException("Close the other Upracadabra instance before installing.");
            var result=await backend.LaunchInstallerAsync(offer,cancellationToken);
            if(result==InstallerHandoffResult.Started)checkedOffer=null;
            return result;
        }
        finally { gate.Release(); }
    }
}
