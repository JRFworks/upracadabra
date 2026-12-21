using Upracadabra.Core;
using Xunit;
namespace Upracadabra.Tests;
public sealed class BundledLegalDocumentsTests
{
    private static string Root()
    {
        var directory=new DirectoryInfo(AppContext.BaseDirectory);
        while(directory is not null && !File.Exists(Path.Combine(directory.FullName,"Directory.Build.props")))directory=directory.Parent;
        return directory?.FullName??throw new InvalidOperationException("Source root missing.");
    }
    [Fact] public void MitLicenseIsAvailableCompletelyOffline()
    {
        Assert.Equal(File.ReadAllText(Path.Combine(Root(),"LICENSE.txt")),BundledLegalDocuments.License);
        Assert.StartsWith("MIT License", BundledLegalDocuments.License);
        Assert.Contains("Copyright (c) 2026 JRFworks", BundledLegalDocuments.License);
        Assert.Contains("sublicense, and/or sell", BundledLegalDocuments.License);
        Assert.Contains("WITHOUT WARRANTY", BundledLegalDocuments.License);
    }
    [Fact] public void PrivacyNoticeTravelsWithTheBuildThatUsesIt()
    {
        Assert.Equal(File.ReadAllText(Path.Combine(Root(), "PRIVACY.md")), BundledLegalDocuments.Privacy);
    }
    [Fact] public void ThirdPartyTextsRemainCompleteAndSeparateFromTheProjectLicense()
    {
        Assert.Equal(File.ReadAllText(Path.Combine(Root(),"THIRD-PARTY-NOTICES.txt")),BundledLegalDocuments.ThirdPartyNotices);
        Assert.Contains("Notwithstanding any other terms",BundledLegalDocuments.ThirdPartyNotices);
        Assert.DoesNotContain("Copyright (c) 2026 JRFworks",BundledLegalDocuments.ThirdPartyNotices);
    }
}
