using Upracadabra.Core.Catalog;
using Xunit;

namespace Upracadabra.Tests;

public class VersionSelectionTests
{
    private static ReleaseMetadata Release(string version, string channel = "") => new("source", "Example.App", version, channel, "x64", "exe", null);
    private static VersionRelation Compare(ReleaseMetadata candidate, string version) => Version.TryParse(candidate.Version, out var a) && Version.TryParse(version, out var b)
        ? a.CompareTo(b) switch { < 0 => VersionRelation.Less, 0 => VersionRelation.Equal, _ => VersionRelation.Greater } : VersionRelation.Unknown;
    [Fact] public void UnsortedNumericCandidatesSelectOneTen() => Assert.Equal("1.10", VersionSelection.Greatest([Release("1.9"), Release("1.10"), Release("1.8")], "", Compare)?.Version);
    [Fact] public void IncomparableCandidatePreventsGreatestClaim() => Assert.Null(VersionSelection.Greatest([Release("1.9"), Release("unorderable")], "", Compare));
    [Fact] public void UnknownChannelDoesNotAssumeStable() => Assert.Null(VersionSelection.Greatest([Release("1.9")], null, Compare));
    [Fact] public void BetaCannotReplaceStable() => Assert.Equal("1.9", VersionSelection.Greatest([Release("1.9"), Release("2.0", "beta")], "", Compare)?.Version);
    [Fact] public void EditionAndSourceCannotBeMixed() => Assert.Null(VersionSelection.Greatest([Release("1.9"), Release("2.0") with { PackageId = "Different.Edition" }], "", Compare));
}
