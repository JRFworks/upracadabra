using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace Upracadabra.Core.AppUpdates;

// Read corroborating identifiers and digest only. Neither the URL nor switches in YAML
// are passed to a downloader or process. Accept just the reviewed x64 machine recipe.
public sealed record PythonSetupManifest(Guid Product, string Sha256)
{
    public static PythonSetupManifest? Read(string? yaml, string version, Guid family, IReadOnlyList<string> productCodes)
    {
        if (yaml is not { Length: > 0 and <= 131072 } || family == Guid.Empty || !PythonSetupPolicy.Stable(version))
            return null;
        try
        {
            var reader = new Parser(new StringReader(yaml));
            var depth = 0;
            while (reader.MoveNext())
            {
                if (reader.Current is AnchorAlias or NodeEvent { Anchor.IsEmpty: false }) return null;
                if (reader.Current is MappingStart or SequenceStart && ++depth > 12) return null;
                if (reader.Current is MappingEnd or SequenceEnd) depth--;
            }
            var stream = new YamlStream();
            stream.Load(new StringReader(yaml));
            if (stream.Documents is not [{ RootNode: YamlMappingNode root }]
                || Value(root, "PackageIdentifier") != PythonSetupPolicy.Package || Value(root, "PackageVersion") != version
                || Value(root, "ManifestType") != "installer" || root.Children.ContainsKey("Channel")
                || !root.Children.TryGetValue("Installers", out var list) || list is not YamlSequenceNode installers
                || installers.Children.Count is < 1 or > 24 || installers.Children.Any(n => n is not YamlMappingNode)) return null;
            var x64 = installers.Children.Cast<YamlMappingNode>()
                .Where(n => Value(n, "Architecture") == "x64" && Value(n, "Scope") == "machine").ToArray();
            if (x64 is not [var row] || Value(row, "InstallerType") != "burn" || Value(row, "UpgradeBehavior") != "install"
                || Value(row, "ElevationRequirement") != "elevatesSelf"
                || Value(row, "InstallerUrl") != PythonSetupPolicy.Installer(version).AbsoluteUri
                || Value(row, "InstallerSha256") is not { } digest || !PythonSetupPolicy.IsHash(digest)
                || !Guid.TryParseExact(Value(row, "ProductCode"), "B", out var product) || product == Guid.Empty || product == family
                || productCodes.Count(code => Guid.TryParseExact(code, "B", out var id) && id == product) != 1
                || !row.Children.TryGetValue("AppsAndFeaturesEntries", out var entries)
                || entries is not YamlSequenceNode { Children: [YamlMappingNode registration] }
                || Value(registration, "DisplayVersion") != PythonSetupPolicy.RegistrationVersion(version)
                || !Guid.TryParseExact(Value(registration, "UpgradeCode"), "B", out var upgrade) || upgrade != family) return null;
            return new(product, digest);
        }
        catch (Exception error) when (error is YamlException or ArgumentException or InvalidOperationException) { return null; }
    }

    private static string? Value(YamlMappingNode node, string name) =>
        node.Children.TryGetValue(name, out var child) && child is YamlScalarNode scalar ? scalar.Value : null;
}
