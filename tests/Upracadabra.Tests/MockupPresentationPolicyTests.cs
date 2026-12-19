using Upracadabra.Core.Catalog;
using Upracadabra.Core.Presentation;
using Xunit;
namespace Upracadabra.Tests;
public sealed class MockupPresentationPolicyTests
{
    private static AppRow Row=>new(new("fixture","Example","Publisher","1.0","x64","user","",["Fixture"]),new(MatchConfidence.High,CheckOutcome.Success,
        new(ManifestResolver.PublicSourceId,"Example.App","1.0","","x64","msi",null),VersionRelation.Equal,DateTimeOffset.UtcNow,"exact fixture"){ProductPage=new("https://example.test/product")},AppStatus.NoNewerCatalogVersion,false);
    [Fact]public void ProductPageNeedsFreshExactMetadataAndSafeHttps()
    {var row=Row;Assert.True(ProductPagePolicy.IsActionable(row,DateTimeOffset.UtcNow));Assert.False(ProductPagePolicy.IsActionable(row with{IsStale=true},DateTimeOffset.UtcNow));
        Assert.False(ProductPagePolicy.IsActionable(row with{Catalog=row.Catalog with{Confidence=MatchConfidence.Ambiguous}},DateTimeOffset.UtcNow));
        foreach(var uri in new[]{"https://example.test/setup.exe","http://example.test/product","https://example.test/product?token=private"})
            Assert.False(ProductPagePolicy.IsActionable(row with{Catalog=row.Catalog with{ProductPage=new(uri)}},DateTimeOffset.UtcNow));}
    [Fact]public void UnknownAndStaleRowsCannotSayUpToDate()
    {var row=Row;Assert.True(CatalogStatusPresentation.CanSayUpToDate(row,DateTimeOffset.UtcNow));
        foreach(var changed in new[]{row with{IsStale=true},row with{Status=AppStatus.UnknownVersion},row with{Catalog=row.Catalog with{Relation=VersionRelation.Unknown}},row with{Catalog=row.Catalog with{Confidence=MatchConfidence.None}},row with{Installed=row.Installed with{ConflictingVersions=true}}})
            Assert.False(CatalogStatusPresentation.CanSayUpToDate(changed,DateTimeOffset.UtcNow));}
    [Fact]public void DetailsGrowthAndCollapseAreBoundedAndPreserveResizeIntent()
    {var sizing=new DetailsSizingPolicy();Assert.Equal(980,sizing.Expand(760,560,1100,220,false));Assert.Equal(680,sizing.Collapse(900,560,1100,false));
        Assert.Equal(1100,sizing.Expand(1050,560,1100,220,false));Assert.Equal(1050,sizing.Collapse(1100,560,1100,false));}
    [Fact]public void MaximizedDetailsDoNotResizeTheOuterWindow()
    {var sizing=new DetailsSizingPolicy();Assert.Equal(1100,sizing.Expand(1100,560,1100,220,true));Assert.Equal(1100,sizing.Collapse(1100,560,1100,true));
        Assert.Equal(980,sizing.Expand(760,560,1100,220,false));Assert.Equal(1100,sizing.Collapse(1100,560,1100,true));Assert.Equal(760,sizing.Restore(980,560,1100));}
}
