using System.Text.Json;
using System.Text.Json.Nodes;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Xunit;

namespace Upracadabra.Tests;

public sealed class StorePrecedenceTests
{
    internal const string Family = "Fixture.App_0123456789abc";
    internal const string FullName = "Fixture.App_1.0.0.0_x64__0123456789abc";
    internal static AppRow NativeRow()
    {
        var app = new InstalledApp("family:" + Family + ":user", "Store fixture", "Fixture publisher", "1.0.0.0", "x64", "user", "", ["fixture"])
        { PackageFamilyName = Family, InstallerType = "msix",
            IdentityEvidence = [new("msix", Family, "Fixture.App", "Fixture publisher", "1.0.0.0", "user", FullName: FullName, Architecture: "x64")] };
        return NativeScanFixture.Available(new(app, new(MatchConfidence.High, CheckOutcome.Success,
            new(ManifestResolver.PublicSourceId, "Fixture.App", "2.0.0.0", "", "x64", "msix", null) { Scope = "user", IsApplicable = true },
            VersionRelation.Greater, DateTimeOffset.UtcNow, "Fresh native fixture"), AppStatus.UpdateAvailable, false));
    }
    // A real deserialization boundary: baseline code ignores this optional field,
    // so red tests exercise behavior without requiring an unimplemented CLR type.
    internal static AppRow WithStore(AppRow row, int outcome = 2, Action<JsonObject>? change = null)
    {
        var proof = JsonSerializer.SerializeToNode(new {
            Outcome = outcome, RuleId = "microsoft-store-cli-scoped-v1", CliVersion = "22608.1401.7.0",
            InstalledFingerprint = UpdatePlanningRequest.Fingerprint(row.Installed), IdentityKind = 0,
            QueryIdentity = Family, RegistrationIdentity = FullName, InstalledVersion = "1.0.0.0",
            Scope = "user", Architecture = "x64", CheckedAt = DateTimeOffset.UtcNow,
            Reason = "Captured exact-family Store response", IsCached = false,
            ProductPage = "https://apps.microsoft.com/detail/9ABC01234567" })!.AsObject();
        change?.Invoke(proof);
        var catalog = JsonSerializer.SerializeToNode(row.Catalog)!.AsObject(); catalog["Store"] = proof;
        return row with { Catalog = catalog.Deserialize<CatalogResult>()! };
    }

    [Fact]
    public void StoreCurrentBlocksNativeReviewAndNewerReferenceActions()
    {
        var row = WithStore(NativeRow()); var now = DateTimeOffset.UtcNow;
        Assert.False(AppUpdateEligibility.CanReview(row, now));
        Assert.False(RowPresentation.HasNewerObservation(row, now));
        Assert.False(RowPresentation.HasVisibleAvailableVersion(row, now));
        Assert.False(RowPresentation.HasPageAction(row, now));
        Assert.Equal("No update available", RowPresentation.Status(row, now));
        Assert.StartsWith("Microsoft Store reports this app is up to date.", RowDetailsFormatter.Format(row));
        Assert.Equal("2.0.0.0", row.Catalog.Latest!.Version);
        Assert.Equal(VersionRelation.Greater, row.Catalog.Relation);
    }

    [Theory]
    [InlineData(VersionRelation.Greater)]
    [InlineData(VersionRelation.Equal)]
    [InlineData(VersionRelation.Less)]
    [InlineData(VersionRelation.Unknown)]
    public void StoreCurrentWinsWithoutRewritingOtherSourceVersionEvidence(VersionRelation relation)
    {
        var row = WithStore(NativeRow());
        var result = row.Catalog with { Relation = relation };
        var evaluated = AppStatusEvaluator.Evaluate(row.Installed, result, DateTimeOffset.UtcNow);
        Assert.Equal(AppStatus.NoNewerCatalogVersion, evaluated.Status);
        Assert.False(evaluated.IsStale);
        Assert.Equal("No update available", RowPresentation.Status(evaluated, DateTimeOffset.UtcNow));
        Assert.Equal(relation, evaluated.Catalog.Relation);
        Assert.Equal("2.0.0.0", evaluated.Catalog.Latest!.Version);
    }

    [Theory]
    [InlineData("expired")][InlineData("future")][InlineData("fingerprint")][InlineData("family")]
    [InlineData("full-name")][InlineData("version")][InlineData("scope")][InlineData("architecture")]
    [InlineData("rule")][InlineData("cli-version")][InlineData("cached")][InlineData("unknown")]
    [InlineData("failed")][InlineData("unsupported")]
    public void InvalidStoreOpinionCannotSuppressOtherValidUpdates(string mismatch)
    {
        var row = WithStore(NativeRow(), change: proof => {
            switch (mismatch)
            {
                case "expired": proof["CheckedAt"] = JsonValue.Create(DateTimeOffset.UtcNow.AddMinutes(-31)); break;
                case "future": proof["CheckedAt"] = JsonValue.Create(DateTimeOffset.UtcNow.AddMinutes(2)); break;
                case "fingerprint": proof["InstalledFingerprint"] = "changed"; break;
                case "family": proof["QueryIdentity"] = "Other.App_0123456789abc"; break;
                case "full-name": proof["RegistrationIdentity"] = "Other.App_1.0.0.0_x64__0123456789abc"; break;
                case "version": proof["InstalledVersion"] = "0.9.0.0"; break;
                case "scope": proof["Scope"] = "machine"; break;
                case "architecture": proof["Architecture"] = "x86"; break;
                case "rule": proof["RuleId"] = "unreviewed"; break;
                case "cli-version": proof["CliVersion"] = "22607.1.0.0"; break;
                case "cached": proof["IsCached"] = true; break;
                case "unknown": proof["Outcome"] = 1; break;
                case "failed": proof["Outcome"] = 4; break;
                case "unsupported": proof["Outcome"] = 0; break;
            }
        });
        Assert.True(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
        Assert.True(RowPresentation.HasNewerObservation(row));
        Assert.DoesNotContain("Microsoft Store reports this app is up to date.", RowDetailsFormatter.Format(row));
    }

    [Fact]
    public void ConfirmedStoreOpinionRemainsIndependentOfFailedCommunityCheck()
    {
        var row = WithStore(NativeRow());
        row = AppStatusEvaluator.Evaluate(row.Installed, row.Catalog with { Outcome = CheckOutcome.Failed, Latest = null }, DateTimeOffset.UtcNow);
        Assert.False(row.IsStale);
        Assert.Equal(AppStatus.NoNewerCatalogVersion, row.Status);
        Assert.Equal("No update available", RowPresentation.Status(row, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void StoreOfferRequiresCurrentRowAndCannotEnterBatch()
    {
        var row = WithStore(NativeRow(), 3, proof => proof.Remove("ProductPage"));
        var now = DateTimeOffset.UtcNow;
        var vm = new MainWindowViewModel(new(new NoLookup(), new NoLookup()));
        try
        {
            vm.SetSnapshot(new([row], [], now, now, true));
            var displayed = Assert.Single(vm.VisibleApps);
            Assert.True(vm.CanOpenStoreOffer(displayed));
            Assert.Empty(vm.AutomaticUpdateQueue);
            Assert.Contains("1 of 1", vm.CoverageSummary);
            Assert.DoesNotContain("1 of 1 packaged apps", vm.CoverageSummary);
            Assert.DoesNotContain("1 of 1 desktop apps", vm.CoverageSummary);
            vm.SetSnapshot(new([WithStore(NativeRow())], [], now, now, true));
            Assert.False(vm.CanOpenStoreOffer(displayed));
        }
        finally { vm.StopDependencyChecks(); }
    }
    private sealed class NoLookup : IInventoryReader, ICatalogResolver
    {
        public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => throw new InvalidOperationException();
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken ct) => throw new InvalidOperationException();
    }

    [Fact]
    public void ConfirmedStoreOfferCannotBorrowNativeExecutionOrItsTargetVersion()
    {
        var row = WithStore(NativeRow(), 3);
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
        Assert.Equal("Update in Store", RowPresentation.Status(row, DateTimeOffset.UtcNow));
        Assert.False(RowPresentation.HasVisibleAvailableVersion(row));
    }
}
