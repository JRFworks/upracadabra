using Upracadabra.Core.Updates;
using System.IO;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
namespace Upracadabra.App.Updates;
public static class OwnPackageValidation
{
    public static void ValidateMetadata(Stream packageStream, SelfUpdatePolicy policy, string version)
    {
        using var archive = new ZipArchive(packageStream, ZipArchiveMode.Read, true);
        var specs = archive.Entries.Where(x => x.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)).ToList();
        if (specs.Count != 1 || specs[0].Length > 100_000) throw new InvalidDataException("Own-app package metadata is missing or excessive.");
        using var content = specs[0].Open(); using var reader = XmlReader.Create(content, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 100_000 });
        var document = XDocument.Load(reader); var metadata = document.Root?.Elements().SingleOrDefault(x => x.Name.LocalName == "metadata");
        string? Field(string name) => metadata?.Elements().SingleOrDefault(x => x.Name.LocalName == name)?.Value;
        if (Field("id") != policy.PackageId || Field("version") != version || Field("channel") != policy.Channel || Field("rid") != "win-" + policy.Architecture || Field("machineArchitecture") != policy.Architecture)
            throw new InvalidDataException("Downloaded package identity, version, channel or architecture differs from the checked release.");
    }
}
