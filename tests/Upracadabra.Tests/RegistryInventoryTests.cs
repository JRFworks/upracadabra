using Upracadabra.Core.Inventory;
using Xunit;

namespace Upracadabra.Tests;

public class RegistryInventoryTests
{
    [Fact] public void RegistryViewDoesNotProveInstalledArchitecture()
    {
        var app = RegistryInventoryParser.Parse(new("{11111111-1111-1111-1111-111111111111}", "Example", "1.0", "Publisher", "machine", "32", false));
        Assert.NotNull(app); Assert.Null(app.Architecture); Assert.NotNull(app.ProductCode);
    }
    [Fact] public void OrdinaryUninstallerKeyDoesNotBecomeCatalogIdentity()
    {
        var app = RegistryInventoryParser.Parse(new("ArbitraryName", "Example", "1.0", "Publisher", "user", "64", false));
        Assert.NotNull(app); Assert.Null(app.ProductCode); Assert.Null(app.CatalogPackageId);
    }
    [Theory] [InlineData("", false)] [InlineData("Component", true)]
    public void EmptyNamesAndSystemComponentsAreExcluded(string name, bool component) => Assert.Null(RegistryInventoryParser.Parse(new("key", name, "1", "Publisher", "user", "64", component)));
}
