using Upracadabra.App.Updates;
using Upracadabra.Core.Updates;
using Xunit;
namespace Upracadabra.Tests;
public class GitHubSourcePolicyTests
{
    private const string Repo="https://github.com/JRFworks/upracadabra";
    private static SelfUpdatePolicy Policy=>new("JRF.Upracadabra","win-x64-stable","x64","0.1.7",Repo);
    private static SelfUpdateOffer Offer=>new(Guid.NewGuid(),"JRF.Upracadabra","0.1.8","win-x64-stable","x64",Repo);
    [Fact]public void ApprovedPublicRepositoryIsAnAllowedSource()=>Policy.Validate(Offer);
    [Theory][InlineData("https://github.com/Other/upracadabra")][InlineData("https://github.com/JRFworks/upracadabra?token=secret")][InlineData("http://github.com/JRFworks/upracadabra")][InlineData("https://user:pass@github.com/JRFworks/upracadabra")]
    public void RedirectedCredentialedOrDifferentRepositoryIsRejected(string source)=>Assert.Throws<InvalidDataException>(()=>Policy.Validate(Offer with{FeedDirectory=source}));
    [Fact]public async Task PublicCheckNeverDownloadsOrApplies()
    { var backend=new Fake(); var service=new SelfUpdateService(backend,Policy,()=>true); await service.CheckAsync(CancellationToken.None);Assert.Equal(0,backend.Mutations); }
    private sealed class Fake:ISelfUpdateBackend
    {
        public int Mutations;
        public Task<SelfUpdateOffer?> CheckAsync(CancellationToken ct)=>Task.FromResult<SelfUpdateOffer?>(Offer);
        public Task DownloadAndValidateAsync(SelfUpdateOffer offer,IProgress<int>? progress,CancellationToken ct){Mutations++;return Task.CompletedTask;}
        public Task<InstallerHandoffResult> LaunchInstallerAsync(SelfUpdateOffer offer,CancellationToken ct){Mutations++;return Task.FromResult(InstallerHandoffResult.Started);}
    }
}
