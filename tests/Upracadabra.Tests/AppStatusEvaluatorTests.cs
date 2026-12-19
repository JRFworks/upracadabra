using Upracadabra.Core.Inventory;
using Upracadabra.Core.Catalog;
using Xunit;

namespace Upracadabra.Tests;

public class AppStatusEvaluatorTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly InstalledApp App = new("a", "App", "Publisher", "1.0", "x64", "user", "", ["fixture"]);
    private static readonly ReleaseMetadata Latest = new(ManifestResolver.PublicSourceId, "Example.App", "2.0", "", "x64", "exe", null);
    private static CatalogResult Result(VersionRelation relation = VersionRelation.Greater) => new(MatchConfidence.High, CheckOutcome.Success, Latest, relation, Now, "product code");
    [Theory] [InlineData(VersionRelation.Greater, AppStatus.UpdateAvailable)] [InlineData(VersionRelation.Equal, AppStatus.NoNewerCatalogVersion)] [InlineData(VersionRelation.Less, AppStatus.InstalledNewer)] [InlineData(VersionRelation.Unknown, AppStatus.UnknownVersion)]
    public void ComparableVersionStatus(VersionRelation relation, AppStatus status) => Assert.Equal(status, AppStatusEvaluator.Evaluate(App, Result(relation), Now).Status);
    [Theory] [InlineData(CheckOutcome.Unmatched, AppStatus.Unmatched)] [InlineData(CheckOutcome.Ambiguous, AppStatus.Ambiguous)] [InlineData(CheckOutcome.Failed, AppStatus.CheckFailed)] [InlineData(CheckOutcome.NotChecked, AppStatus.NotChecked)]
    public void UnresolvedStatus(CheckOutcome outcome, AppStatus status) => Assert.Equal(status, AppStatusEvaluator.Evaluate(App, Result() with { Outcome = outcome }, Now).Status);
    [Fact] public void FailedRecheckCannotKeepCurrentAllClear()
    {
        var row = AppStatusEvaluator.Evaluate(App, Result(VersionRelation.Equal) with { Outcome = CheckOutcome.Failed }, Now);
        Assert.Equal(AppStatus.CheckFailed, row.Status); Assert.True(row.IsStale);
    }
    [Fact] public void UnknownInstalledVersionChannelOrConflictCannotClaimCurrent()
    {
        foreach (var unknown in new[] { App with { InstalledVersion = null }, App with { Channel = null }, App with { ConflictingVersions = true }, App with { Channel = "beta" } })
            Assert.Equal(AppStatus.UnknownVersion, AppStatusEvaluator.Evaluate(unknown, Result(), Now).Status);
    }
    [Fact] public void IncompatibleNewestRemainsVisible()
    {
        var row = AppStatusEvaluator.Evaluate(App, Result() with { Latest = Latest with { IsApplicable = false } }, Now);
        Assert.Equal("2.0", row.Catalog.Latest?.Version); Assert.Equal(AppStatus.UpdateAvailable, row.Status); Assert.True(row.NoCompatibleInstaller);
    }
    [Fact] public void OldSourceTimestampMarksResultStale() => Assert.True(AppStatusEvaluator.Evaluate(App, Result() with { Latest = Latest with { SourceUpdatedAt = Now.AddDays(-2) } }, Now).IsStale);
}
