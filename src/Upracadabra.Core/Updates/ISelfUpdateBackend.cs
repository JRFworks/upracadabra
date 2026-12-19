namespace Upracadabra.Core.Updates;
public interface ISelfUpdateBackend
{
    Task<SelfUpdateOffer?> CheckAsync(CancellationToken cancellationToken);
    Task DownloadAndValidateAsync(SelfUpdateOffer offer, IProgress<int>? progress, CancellationToken cancellationToken);
    Task<InstallerHandoffResult> LaunchInstallerAsync(SelfUpdateOffer offer, CancellationToken cancellationToken);
}
