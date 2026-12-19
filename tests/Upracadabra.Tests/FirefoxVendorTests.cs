using System.Text.Json;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Xunit;
namespace Upracadabra.Tests;
public class FirefoxVendorTests
{
    internal static InstalledApp App()
    {
        var app = new InstalledApp("arp:firefox", "Mozilla Firefox (x64 en-US)", "Mozilla", "145.0.2", null, "machine", null, ["Registry"])
        { ProductCode = "Mozilla Firefox 145.0.2 (x64 en-US)", IdentityEvidence = [new("registry", "Mozilla Firefox 145.0.2 (x64 en-US)", "Mozilla Firefox (x64 en-US)", "Mozilla", "145.0.2", "machine", "64", PayloadRoot: @"C:\Program Files\Mozilla Firefox")] };
        var h = new string('A', 64);
        return app with { FirefoxInstallation = new(UpdatePlanningRequest.Fingerprint(app), @"C:\Program Files\Mozilla Firefox", "1:2", "1:3", h, "145.0.2", "x64", "en-US", h, h, h, "308046B0AF4A39CB", 1, h, h) { LauncherTelemetry = new(FirefoxLauncherTelemetryState.Enabled, FirefoxLauncherTelemetryState.Enabled) } };
    }
    internal static ReleaseObservation Observation(InstalledApp a, DateTimeOffset now) => new(new("mozilla", "product-details.mozilla.org", "firefox-stable", a.Channel, a.Identity, a.Scope, a.Architecture, a.ProductCode, a.PackageFamilyName) { InstalledVersion = a.InstalledVersion, IndependentIdentity = true, InstalledName = a.Name, InstalledPublisher = a.Publisher, IdentityEvidence = a.IdentityEvidence, ReleaseChannel = "stable" }, "158.0", VersionRelation.Unknown, ObservationState.Fresh, now, null, new("https://product-details.mozilla.org/1.0/firefox_versions.json"), null, "Official");
    [Fact] public void SelectsLatest158OverNative157WithoutChangingNativeChannel()
    {
        var a=App();var now=DateTimeOffset.UtcNow;var native=new CatalogResult(MatchConfidence.High,CheckOutcome.Success,new("winget","Mozilla.Firefox","157.0.1","","x64","exe",null),VersionRelation.Greater,now,"");
        var target=FirefoxVendorPolicy.Select(a,native,[Observation(a,now)],now);
        Assert.NotNull(target);Assert.Equal("158.0",target.Version);Assert.Null(a.Channel);Assert.Equal("157.0.1",native.Latest!.Version);
    }
    [Fact] public void AbsentOptionalProofPreservesLegacySerialization()
    {
        var a=App() with { FirefoxInstallation=null };var json=JsonSerializer.Serialize(a);
        Assert.DoesNotContain("FirefoxInstallation",json);Assert.Equal(UpdatePlanningRequest.Fingerprint(a),UpdatePlanningRequest.Fingerprint(JsonSerializer.Deserialize<InstalledApp>(json)!));
    }
    [Theory] [InlineData("missing")] [InlineData("duplicate")] [InlineData("invalid")]
    public void ChecksumRejectsAmbiguity(string kind)
    {
        var line=new string('a',128)+"  "+FirefoxVendorPolicy.ArtifactPath("158.0")+"\n";
        Assert.Throws<InvalidOperationException>(()=>FirefoxVendorPolicy.ParseChecksum(kind=="duplicate"?line+line:kind=="invalid"?"oops":new string('a',128)+"  other", "158.0"));
    }
    [Fact] public void UnorderedChecksumsSelectExactPath() => Assert.Equal(new string('A',128),FirefoxVendorPolicy.ParseChecksum(new string('b',128)+"  other\n"+new string('a',128)+"  "+FirefoxVendorPolicy.ArtifactPath("158.0"),"158.0"));
}
