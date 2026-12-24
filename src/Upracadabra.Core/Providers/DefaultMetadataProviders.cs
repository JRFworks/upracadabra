using Upracadabra.Core.Catalog;
namespace Upracadabra.Core.Providers;
public static class DefaultMetadataProviders
{
    private static readonly BoundedMetadataClient SharedClient = new();
    private static readonly BoundedMetadataClient AdobeClient = new(maxBytes: 1048576, timeout: TimeSpan.FromSeconds(6));
    private static readonly BoundedMetadataClient DesktopClient = BoundedMetadataClient.ForDesktopCatalogs();
    public static IReadOnlyList<MetadataMapping> Mappings { get; } = Array.AsReadOnly(new MetadataMapping[] {
        new(ManifestResolver.PublicSourceId, "Mozilla.Firefox", "", MozillaReleaseProvider.Id, "product-details.mozilla.org", "firefox-stable", new("https://www.firefox.com/en-US/download/all/desktop-release/")),
        new(ManifestResolver.PublicSourceId, "Mozilla.Firefox.ESR", "", MozillaReleaseProvider.Id, "product-details.mozilla.org", "firefox-esr", new("https://www.firefox.com/en-US/download/all/desktop-esr/")),
        new(ManifestResolver.PublicSourceId, "Notepad++.Notepad++", "", GitHubReleaseProvider.Id, "github.com", "notepad-plus-plus/notepad-plus-plus", new("https://notepad-plus-plus.org/downloads/")),
        new(ManifestResolver.PublicSourceId, "KeePassXCTeam.KeePassXC", "", GitHubReleaseProvider.Id, "github.com", "keepassxreboot/keepassxc", new("https://keepassxc.org/download/")),
        new(ManifestResolver.PublicSourceId,"Microsoft.PowerToys","",GitHubReleaseProvider.Id,"github.com","microsoft/PowerToys",new("https://learn.microsoft.com/en-us/windows/powertoys/install")),
        new(ManifestResolver.PublicSourceId,"Microsoft.PowerShell","",GitHubReleaseProvider.Id,"github.com","PowerShell/PowerShell",new("https://learn.microsoft.com/en-us/powershell/scripting/install/install-powershell-on-windows")) });
    public static ProviderCatalogResolver CreateResolver(IReadOnlyCatalog catalog, Func<string, string, string?>? officeChannel = null,
        AppUpdates.IPythonSetupSource? python = null, Func<string, string, bool>? stableBuildTools = null,
        Func<ProviderBinding, bool>? localSetup = null)
        => new(catalog, [new MozillaReleaseProvider(SharedClient), new GitHubReleaseProvider(SharedClient),
            new AdobeReleases(AdobeClient), new DesktopReleases(DesktopClient),
            new WindowsPublisherReleases(DesktopClient, officeChannel, stableBuildTools, localSetup)], Mappings, python: python);
}
