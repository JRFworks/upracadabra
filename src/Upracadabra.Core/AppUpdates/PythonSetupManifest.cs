using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace Upracadabra.Core.AppUpdates;

// Read corroborating identifiers and digest only. Neither the URL nor switches in YAML
// are passed to a downloader or process. Accept just the reviewed x64 machine recipe.
public sealed record PythonSetupManifest(Guid Product, string Sha256)
{
    public static PythonSetupManifest? Read(string? yaml, string version, Guid family, IReadOnlyList<string> productCodes)
        => PythonSetupPolicy.Stable(version) ? Parse(yaml, version, family, productCodes, native: false) : null;

    // WinGet correlates the per-user bundle, even for a system-wide interpreter.
    // Both recipes must name the exact same official installer and replacement.
    public static PythonSetupManifest? ReadWinGet(string? yaml, string version, Guid family, IReadOnlyList<string> productCodes)
        => PythonWinGetPolicy.Stable(version) ? Parse(yaml, version, family, productCodes, native: true) : null;

    private static PythonSetupManifest? Parse(string? yaml, string version, Guid family, IReadOnlyList<string> productCodes, bool native)
    {
        if (yaml is not { Length: > 0 and <= 131072 } || family == Guid.Empty)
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
                || Value(root, "PackageIdentifier") != (native ? PythonWinGetPolicy.Package : PythonSetupPolicy.Package) || Value(root, "PackageVersion") != version
                || Value(root, "ManifestType") != "installer" || root.Children.ContainsKey("Channel")
                || !root.Children.TryGetValue("Installers", out var list) || list is not YamlSequenceNode installers
                || installers.Children.Count is < 1 or > 24 || installers.Children.Any(n => n is not YamlMappingNode)) return null;
            var x64 = installers.Children.Cast<YamlMappingNode>().Where(n => Value(n, "Architecture") == "x64").ToArray();
            var machine = Recipe("machine");
            if (machine is null || !native) return machine;
            return x64.Count(n => Value(n, "InstallerType") == "burn") == 2 && Recipe("user") == machine ? machine : null;

            PythonSetupManifest? Recipe(string scope)
            {
                var raw = native ? PythonWinGetPolicy.RegistrationVersion(version) : PythonSetupPolicy.RegistrationVersion(version);
                if (x64.Where(n => Value(n, "Scope") == scope).ToArray() is not [var row]
                    || Value(row, "InstallerType") != "burn" || Value(row, "UpgradeBehavior") != "install"
                    || scope == "machine" && Value(row, "ElevationRequirement") != "elevatesSelf"
                    || scope == "user" && Value(row, "ElevationRequirement") is not (null or "elevatesSelf")
                    || Value(row, "InstallerUrl") != $"https://www.python.org/ftp/python/{version}/python-{version}-amd64.exe"
                    || Value(row, "InstallerSha256") is not { } digest || !PythonSetupPolicy.IsHash(digest)
                    || !Guid.TryParseExact(Value(row, "ProductCode"), "B", out var product) || product == Guid.Empty || product == family
                    || productCodes.Count(code => Guid.TryParseExact(code, "B", out var id) && id == product) != 1
                    || !row.Children.TryGetValue("AppsAndFeaturesEntries", out var entries)
                    || entries is not YamlSequenceNode { Children: [YamlMappingNode registration] }
                    || Value(registration, "DisplayVersion") != raw
                    || !Guid.TryParseExact(Value(registration, "UpgradeCode"), "B", out var upgrade) || upgrade != family) return null;
                return new(product, digest);
            }
        }
        catch (Exception error) when (error is YamlException or ArgumentException or InvalidOperationException) { return null; }
    }

    private static string? Value(YamlMappingNode node, string name) =>
        node.Children.TryGetValue(name, out var child) && child is YamlScalarNode scalar ? scalar.Value : null;
}
