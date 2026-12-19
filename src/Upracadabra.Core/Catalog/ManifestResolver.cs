using YamlDotNet.RepresentationModel;
using YamlDotNet.Core;

namespace Upracadabra.Core.Catalog;

public static class ManifestResolver
{
    public const string PublicSourceId = "Microsoft.Winget.Source_8wekyb3d8bbwe";

    public static InstallationFacts? FindInstallationFacts(ReleaseMetadata installedRelease, Upracadabra.Core.Inventory.InstalledApp app, string yaml)
    {
        if (installedRelease.SourceId != PublicSourceId || yaml.Length > 2_000_000) return null;
        try
        {
            var stream = new YamlStream(); stream.Load(new StringReader(yaml));
            if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode root ||
                Value(root, "PackageIdentifier") != installedRelease.PackageId || Value(root, "PackageVersion") != installedRelease.Version ||
                Value(root, "Channel") != installedRelease.Channel || Value(root, "ManifestType") is not ("installer" or "singleton") ||
                !root.Children.TryGetValue(new YamlScalarNode("Installers"), out var node) || node is not YamlSequenceNode installers) return null;
            var facts = new List<InstallationFacts>();
            foreach (var installer in installers.Children.OfType<YamlMappingNode>())
            {
                var codes = new List<string> { Default(installer, root, "ProductCode", "") };
                if (installer.Children.TryGetValue(new YamlScalarNode("AppsAndFeaturesEntries"), out var arp) && arp is YamlSequenceNode entries)
                    codes.AddRange(entries.Children.OfType<YamlMappingNode>().Select(entry => Value(entry, "ProductCode")));
                var codeMatch = !string.IsNullOrWhiteSpace(app.ProductCode) && codes.Contains(app.ProductCode, StringComparer.OrdinalIgnoreCase);
                var familyMatch = !string.IsNullOrWhiteSpace(app.PackageFamilyName) && string.Equals(Default(installer, root, "PackageFamilyName", ""), app.PackageFamilyName, StringComparison.OrdinalIgnoreCase);
                if ((!codeMatch && !familyMatch) || (!string.IsNullOrWhiteSpace(app.ProductCode) && !codeMatch) || (!string.IsNullOrWhiteSpace(app.PackageFamilyName) && !familyMatch)) continue;
                var architecture = Value(installer, "Architecture"); var scope = Default(installer, root, "Scope", "unknown"); var type = Default(installer, root, "InstallerType", "unknown");
                if (architecture is not ("x86" or "x64" or "arm" or "arm64" or "neutral") || scope is not ("user" or "machine") || type == "unknown") continue;
                if (app.Architecture is not null && !string.Equals(app.Architecture, architecture, StringComparison.OrdinalIgnoreCase) ||
                    app.Scope is not null && !string.Equals(app.Scope, scope, StringComparison.OrdinalIgnoreCase) ||
                    !string.IsNullOrWhiteSpace(app.InstallerType) && !string.Equals(app.InstallerType, type, StringComparison.OrdinalIgnoreCase)) continue;
                facts.Add(new(architecture, scope, type, "Exact installation identifier in the installed-version public manifest establishes architecture, scope and installer type."));
            }
            var distinct = facts.Distinct().ToList(); return distinct.Count == 1 ? distinct[0] : null;
        }
        catch (YamlException) { return null; } catch (ArgumentException) { return null; }
    }

    public static ReleaseMetadata? Bind(ReleaseMetadata selected, string yaml)
    {
        if (selected.SourceId != PublicSourceId || selected.IsApplicable != true || yaml.Length > 2_000_000) return null;
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(yaml));
            if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode root) return null;
            if (Value(root, "PackageIdentifier") != selected.PackageId || Value(root, "PackageVersion") != selected.Version ||
                Value(root, "Channel") != selected.Channel || Value(root, "ManifestType") is not ("installer" or "singleton")) return null;
            if (!root.Children.TryGetValue(new YamlScalarNode("Installers"), out var node) || node is not YamlSequenceNode installers) return null;
            var matches = new List<ReleaseMetadata>();
            foreach (var installer in installers.Children.OfType<YamlMappingNode>())
            {
                var type = Default(installer, root, "InstallerType", "unknown");
                var scope = Default(installer, root, "Scope", "unknown");
                Uri.TryCreate(Value(installer, "InstallerUrl"), UriKind.Absolute, out var uri);
                var candidate = selected with { Architecture = Value(installer, "Architecture"), InstallerType = type,
                    Scope = scope, InstallerUri = uri, Sha256 = Value(installer, "InstallerSha256") };
                if (InstallerLinkPolicy.IsExactInstaller(selected, candidate)) matches.Add(candidate);
            }
            return matches.Count == 1 ? matches[0] : null;
        }
        catch (YamlException) { return null; }
        catch (ArgumentException) { return null; }
    }

    private static string Default(YamlMappingNode child, YamlMappingNode root, string key, string fallback) =>
        Value(child, key) is { Length: > 0 } value ? value : Value(root, key) is { Length: > 0 } inherited ? inherited : fallback;
    private static string Value(YamlMappingNode node, string key) =>
        node.Children.TryGetValue(new YamlScalarNode(key), out var value) && value is YamlScalarNode scalar ? scalar.Value ?? "" : "";
}
