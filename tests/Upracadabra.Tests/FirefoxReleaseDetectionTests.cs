using System.Text.Json;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;

namespace Upracadabra.Tests;

public class FirefoxReleaseDetectionTests
{
    private const string Modern = "Mozilla Firefox";
    private const string Arp = @"ARP\Machine\X64\Mozilla Firefox";
    private static InstalledApp App()
    {
        var original = FirefoxVendorTests.App() with { FirefoxInstallation = null };
        var reg = original.IdentityEvidence.Single() with { Key = Modern };
        return original with
        {
            Identity = "fixture:firefox", CatalogPackageId = Arp, ProductCode = Modern.ToLowerInvariant(),
            InstallerType = "exe", Channel = "", IdentityEvidence = [reg, new("winget-arp", Arp, reg.Name,
                reg.Publisher, reg.Version, "machine")]
        };
    }

    private sealed class Releases : IReleaseMetadataProvider
    {
        public string ProviderId => MozillaReleaseProvider.Id;
        public Task<ReleaseObservation> ObserveAsync(ProviderBinding binding, string? installedVersion, CancellationToken token)
            => Task.FromResult(new ReleaseObservation(binding, "150.0", VersionRelation.Greater, ObservationState.Fresh,
                DateTimeOffset.UtcNow, null, BoundedMetadataClient.MozillaEndpoint,
                DefaultMetadataProviders.Mappings.Single(m => m.PackageId == binding.PackageId).OfficialPage, "Fixture release"));
    }

    [Fact]
    public async Task VersionlessRegistrationNeedsFreshChannelEvidenceAndGetsOnlyOfficialInstructions()
    {
        var installed = App();
        Assert.True(FirefoxInstallationReader.IsCandidate(installed));
        Assert.Equal(Modern, FirefoxInstallationReader.RequireRegistrationWitnesses(installed).Key);
        var resolver = new ProviderCatalogResolver(new IndependentInventoryBindingTests.EmptyCatalog(),
            [new Releases()], DefaultMetadataProviders.Mappings);
        var unconfirmed = await resolver.ResolveAsync(installed, default);
        Assert.Equal(VersionRelation.Unknown, unconfirmed.DisplayLatest!.Relation);
        Assert.False(unconfirmed.DisplayLatest.Binding.ComparisonSupported);
        var fingerprint = UpdatePlanningRequest.Fingerprint(installed);
        var verified = installed with { FirefoxRelease = new(fingerprint, new string('A', 64)) };
        Assert.Equal(fingerprint, UpdatePlanningRequest.Fingerprint(verified));
        var result = await resolver.ResolveAsync(verified,default);
        var now = DateTimeOffset.UtcNow;
        var row = AppStatusEvaluator.Evaluate(verified,result,now);
        Assert.Equal(AppStatus.UpdateAvailable, row.Status);
        Assert.True(RowPresentation.HasNewerObservation(row, now));
        Assert.Equal(FirefoxReleaseEvidence.Guide, RowPresentation.GetPageUri(row,now));
        Assert.Equal("Update guide", RowPresentation.PageActionLabel(row,now));
        Assert.Null(result.VendorTarget);
        Assert.False(AppUpdateEligibility.CanReview(row,now));
        Assert.True(FirefoxPrivacyPolicy.BlocksNative(verified,ManifestResolver.PublicSourceId,"Mozilla.Firefox"));
        Assert.Null(JsonSerializer.Deserialize<InstalledApp>(JsonSerializer.Serialize(verified))!.FirefoxRelease);
        Assert.False(verified.FirefoxRelease!.Matches(verified with { Scope="user" }));
    }

    [Fact]
    public void RejectMixedRegistrationsScopesAndChannels()
    {
        var app = App();
        var w = app.IdentityEvidence[0];
        var arp = app.IdentityEvidence[1];
        foreach (var wrong in new[]
        {
            app with { Publisher="Other" }, app with { Scope="user" }, app with { Architecture="arm64" },
            app with { Channel="beta" }, app with { ObservedChannels=["esr"] }, app with { Name="Mozilla Firefox ESR (x64 en-US)" },
            app with { PackageFamilyName="other" }, app with { IdentityEvidenceIncomplete=true },
            app with { ProductCode="Other" }, app with { IdentityEvidence=[w,arp with { Name="Other" }] },
            app with { IdentityEvidence=[w,arp with { Key="Other" }] }, app with { IdentityEvidence=[w,w] },
            app with { IdentityEvidence=[w with { PayloadRoot=null },arp] }, app with { InstalledVersion="145.0b1" }
        })
        {
            Assert.Null(FirefoxReleaseEvidence.Registration(wrong));
            Assert.Throws<InvalidOperationException>(() => FirefoxInstallationReader.RequireRegistrationWitnesses(wrong));
        }
    }
}
