using System.IO.Compression;
using Upracadabra.App.Updates;
using Upracadabra.Core.Updates;
using Xunit;
namespace Upracadabra.Tests;
public class OwnPackageValidationTests
{
    private static SelfUpdatePolicy Policy => new("JRF.Upracadabra", "win-x64-stable", "x64", "0.1.0", Path.Combine(Path.GetTempPath(), "Upracadabra-test-releases"));
    [Theory] [InlineData("JRF.Upracadabra", "win-x64-stable", "win-x64", "x64", true)] [InlineData("Other.App", "win-x64-stable", "win-x64", "x64", false)] [InlineData("JRF.Upracadabra", "beta", "win-x64", "x64", false)] [InlineData("JRF.Upracadabra", "win-x64-stable", "win-x86", "x86", false)]
    public void EmbeddedMetadataMustMatchCheckedRelease(string id, string channel, string rid, string architecture, bool valid)
    {
        using var memory = new MemoryStream(); using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true)) { using var writer = new StreamWriter(zip.CreateEntry("app.nuspec").Open()); writer.Write($"<package><metadata><id>{id}</id><version>0.1.1</version><channel>{channel}</channel><rid>{rid}</rid><machineArchitecture>{architecture}</machineArchitecture></metadata></package>"); }
        memory.Position = 0; if (valid) OwnPackageValidation.ValidateMetadata(memory, Policy, "0.1.1"); else Assert.Throws<InvalidDataException>(() => OwnPackageValidation.ValidateMetadata(memory, Policy, "0.1.1"));
    }
}
