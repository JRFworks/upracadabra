namespace Upracadabra.Core.Updates;
public interface ISelfUpdateBackend
{
    // Metadata only. A version alone is never sufficient to start Setup.
    string? PublishedVersion => null;
    Task<SelfUpdateOffer?> CheckAsync(CancellationToken cancellationToken);
    Task DownloadAndValidateAsync(SelfUpdateOffer offer, IProgress<int>? progress, CancellationToken cancellationToken);
    Task<InstallerHandoffResult> LaunchInstallerAsync(SelfUpdateOffer offer, CancellationToken cancellationToken);
}
