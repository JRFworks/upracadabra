using System.Globalization;
using System.Windows;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Xunit;

namespace Upracadabra.Tests;

public sealed class StoreVersionArrowTests
{
    private static object Present(Upracadabra.Core.Catalog.AppRow row, string property)
        => new RowConverter().Convert(row, typeof(object), property, CultureInfo.InvariantCulture);

    [Fact]
    public void UnknownStoreTargetHidesComparisonArrowWithoutLosingTheOffer()
    {
        var row = StorePrecedenceTests.WithStore(StorePrecedenceTests.NativeRow(), 3);

        Assert.Equal(Visibility.Collapsed, Present(row, "NewerVisible"));
        Assert.Equal(Visibility.Collapsed, Present(row, "AvailableVisible"));
        Assert.Equal("Unknown", Present(row, "Available"));
        Assert.Equal(Visibility.Visible, Present(row, "StoreVersionMissing"));
        Assert.Equal(Visibility.Collapsed, Present(row with { IsStale = true }, "StoreVersionMissing"));
        Assert.Equal(Visibility.Collapsed, Present(StorePrecedenceTests.NativeRow(), "StoreVersionMissing"));
        Assert.Equal(Visibility.Collapsed, Present(StorePrecedenceTests.WithStore(row, 2), "StoreVersionMissing"));
        Assert.Equal("Update in Store", Present(row, "Status"));
        Assert.True(RowPresentation.HasNewerObservation(row, DateTimeOffset.UtcNow));
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void ProvenNewerStoreTargetKeepsItsComparisonArrowWithoutNativeAuthority()
    {
        var row = StorePrecedenceTests.WithStore(StorePrecedenceTests.NativeRow(), 3,
            proof => proof["OfferedVersion"] = "2.1.0.0");

        Assert.Equal(Visibility.Visible, Present(row, "NewerVisible"));
        Assert.Equal(Visibility.Visible, Present(row, "AvailableVisible"));
        Assert.Equal("2.1.0.0", Present(row, "Available"));
        Assert.Equal(Visibility.Collapsed, Present(row, "StoreVersionMissing"));
        Assert.Equal("Update in Store", Present(row, "Status"));
        Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
    }
}
