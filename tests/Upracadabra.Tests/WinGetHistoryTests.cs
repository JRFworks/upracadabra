using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Platform.Windows;
using Xunit;

namespace Upracadabra.Tests;

public class WinGetHistoryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void UnreadableHistoryPreservesOnlyTheExactDefaultDecision(bool? available)
    {
        var row = StorePrecedenceTests.NativeRow();
        var copy = row.Catalog.InstalledCopy!;
        var assessment = copy.UpdateAssessment! with { IsUpdateAvailable = available };
        var snapshot = new InstalledCopySnapshot(assessment.PackageId, assessment.MappedInstalledVersion, "",
            "user", "msix", [], [StorePrecedenceTests.Family]) { UpdateAssessment = assessment };
        var read = WinGetInstalledCopyCatalog.WithVersionHistory(snapshot, () => throw new IOException(), default);
        var result = row with { Catalog = row.Catalog with { InstalledCopy = copy with { UpdateAssessment = read.UpdateAssessment } } };
        Assert.Equal(available == true, AppUpdateEligibility.CanReview(result, DateTimeOffset.UtcNow));
        Assert.Contains("history unavailable", read.AssessmentIssue);
        Assert.Empty(read.UpdateAssessment!.VersionComparisons);
        Assert.False(read.UpdateAssessment.InstalledAtOrBeyond(row.Catalog.Latest!));
        Assert.False(AppUpdateEligibility.CanReview(result with { IsStale = true }, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void MissingEvidenceCannotBeReconstructedFromHistory()
    {
        var empty = new InstalledCopySnapshot("fixture", "1.0", "", "user", "msix", [], []);
        Assert.Null(WinGetInstalledCopyCatalog.WithVersionHistory(empty, () => throw new InvalidOperationException(), default).UpdateAssessment);
        Assert.Throws<OperationCanceledException>(() =>
            WinGetInstalledCopyCatalog.WithVersionHistory(empty, () => [], new CancellationToken(true)));
    }
}
