using Upracadabra.Core.Catalog;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Core;
using System.Security.Cryptography;
using System.Text;
namespace Upracadabra.Core.AppUpdates;
public sealed record FreshInstalledUpdateFacts(string Version,string Channel,string Scope,string Architecture,string InstallerType,bool IdentifiersMatch);
public sealed record CatalogInstallerProof(string Architecture,string InstallerType,string Scope,string Locale,string InstallerUrl,string Sha256,IReadOnlyList<string> ProductCodes,IReadOnlyList<string> PackageFamilyNames,string Fingerprint);
public static partial class AppUpdateGuards
{
    public static bool MatchesInstalledIdentifiers(string? code,string? family,IReadOnlyList<string> codes,IReadOnlyList<string> families)
        => (!string.IsNullOrWhiteSpace(code) || !string.IsNullOrWhiteSpace(family))
            && (code is null || codes.Count==1 && code.Equals(codes[0],StringComparison.OrdinalIgnoreCase))
            && (family is null || families.Count==1 && family.Equals(families[0],StringComparison.OrdinalIgnoreCase));
    public static string? NativeManifestFingerprint(ReleaseMetadata release, string yaml)
        => NativeManifestFingerprint(release, yaml, out _);

    public static string? NativeManifestFingerprint(ReleaseMetadata release, string yaml, out bool onlyWindowsInstaller)
    {
        onlyWindowsInstaller = false;
        try
        {
            var root=ReadManifest(release,yaml);
            if(root is null || root.Children.ContainsKey(new YamlScalarNode("Authentication")))return null;
            var installers=Installers(root).ToArray();
            if(installers.Length==0)return null;
            // Validate the whole metadata set, without claiming which variant the
            // installed-aware native comparator will select at execution time.
            foreach(var installer in installers)
            {
                var hash=Scalar(installer,"InstallerSha256");
                if(installer.Children.ContainsKey(new YamlScalarNode("Authentication"))
                    || !Uri.TryCreate(Scalar(installer,"InstallerUrl"),UriKind.Absolute,out var uri)
                    || !InstallerLinkPolicy.IsSafeHttps(uri) || hash.Length!=64 || hash.Any(c=>!Uri.IsHexDigit(c)))return null;
            }
            // A mixed manifest could select a bootstrapper with different exit
            // codes. Do not infer Windows Installer semantics for those releases.
            onlyWindowsInstaller = root.Children[new YamlScalarNode("Installers")] is YamlSequenceNode all
                && all.Children.Count == installers.Length
                && installers.All(node => Inherited(node, root, "InstallerType", "") is "msi" or "wix");
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(yaml)));
        }
        catch(Exception error)when(error is YamlException or ArgumentException){return null;}
    }
    // Burn is not MSI. Interpret 3010 only for the official v14 redistributable
    // when the exact reviewed manifest declares it a successful exit.
    public static bool DeclaresRuntimeRestart(Inventory.InstalledApp app, ReleaseMetadata release, string yaml)
    {
        if (!VCRuntimeServicingPolicy.MayApply(app, release.SourceId, release.PackageId)
            || release.Channel != "" || !release.Version.StartsWith("14.", StringComparison.Ordinal)
            || !System.Version.TryParse(release.Version, out _) || app.IdentityEvidenceIncomplete || app.ConflictingVersions
            || app.HasConflictingKnownChannels || NativeManifestFingerprint(release, yaml) is null) return false;
        var arch = VCRuntimeServicingPolicy.ArchitectureFor(release.SourceId, release.PackageId)!;
        if (app.Architecture is not null && app.Architecture != arch) return false;

        var root = ReadManifest(release, yaml)!;
        if (root.Children[new YamlScalarNode("Installers")] is not YamlSequenceNode { Children: [YamlMappingNode installer] }
            || Inherited(installer, root, "InstallerType", "") != "burn" || Inherited(installer, root, "Scope", "") != "machine"
            || Scalar(installer, "Architecture") != arch
            || Identifiers(installer, root, "ProductCode") is not [var code] || !Guid.TryParse(code, out var product) || product == Guid.Empty
            || Identifiers(installer, root, "UpgradeCode") is not [var family]
            || !Guid.TryParse(family, out var upgrade) || upgrade != Guid.Parse(VCRuntimeServicingPolicy.UpgradeCode(arch))
            || !Uri.TryCreate(Scalar(installer, "InstallerUrl"), UriKind.Absolute, out var uri)
            || uri.Host != "download.visualstudio.microsoft.com" || !uri.IsDefaultPort
            || !uri.AbsolutePath.EndsWith($"/VC_redist.{arch}.exe", StringComparison.OrdinalIgnoreCase)
            || root.Children.ContainsKey(new YamlScalarNode("ExpectedReturnCodes"))
            || installer.Children.ContainsKey(new YamlScalarNode("ExpectedReturnCodes"))) return false;
        var field = new YamlScalarNode("InstallerSuccessCodes");
        return (installer.Children.TryGetValue(field, out var codes) || root.Children.TryGetValue(field, out codes))
            && codes is YamlSequenceNode values && values.Children.Any(v => v is YamlScalarNode { Value: "3010" });
    }

    public static string? ReadPeArchitecture(ReadOnlySpan<byte> header)
    {
        if(header.Length<64 || header[0]!=0x4d || header[1]!=0x5a)return null;
        var offset=System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header.Slice(0x3c,4));
        if(offset<64 || offset>header.Length-24 || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(offset,4))!=0x00004550)return null;
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(offset+4,2)) switch{0x14c=>"x86",0x8664=>"x64",0xaa64=>"arm64",_=>null};
    }
    public static string? ParseMsiArchitecture(string template)
    {
        var parts=template.Split(';');
        if(parts.Length!=2)return null;
        return parts[0].Trim() switch {"Intel"=>"x86","x64"=>"x64","Arm64"=>"arm64",_=>null};
    }
    public static string? FindInstalledArchitecture(ReleaseMetadata installed,string productCode,string installedType,string scope,string yaml)
    {
        try
        {
            var root=ReadManifest(installed,yaml);if(root is null || string.IsNullOrWhiteSpace(productCode))return null;
            var architectures=Installers(root).Where(node=>InstallerTypesCompatible(installedType,Inherited(node,root,"InstallerType","unknown"))
                && (Inherited(node,root,"Scope","unknown") is "unknown" || Inherited(node,root,"Scope","unknown")==scope)
                && Identifiers(node,root,"ProductCode").Contains(productCode,StringComparer.OrdinalIgnoreCase))
                .Select(node=>Scalar(node,"Architecture")).Distinct(StringComparer.Ordinal).ToArray();
            return architectures.Length==1 && architectures[0] is "x86" or "x64" or "arm64"?architectures[0]:null;
        }
        catch(Exception error)when(error is YamlException or ArgumentException){return null;}
    }
    public static CatalogInstallerProof? FindUniqueInstallerProof(ReleaseMetadata selected,string architecture,string type,string scope,string locale,string yaml)
    {
        try
        {
            var root=ReadManifest(selected,yaml);if(root is null)return null;
            var nodes=Installers(root).Where(node=>Scalar(node,"Architecture")==architecture
                && Inherited(node,root,"InstallerType","unknown")==type
                && (type=="msix" || Inherited(node,root,"Scope","unknown") is "unknown" || Inherited(node,root,"Scope","unknown")==scope)).ToArray();
            // InstallOptions cannot pin Locale. Any differing candidate under the
            // enforceable architecture/type/scope constraints requires a manual route.
            var distinct=nodes.GroupBy(node=>node.ToString(),StringComparer.Ordinal).Select(group=>group.First()).ToArray();
            if(distinct.Length!=1)return null;
            var installer=distinct[0];var installerLocale=Inherited(installer,root,"InstallerLocale","");
            var url=Scalar(installer,"InstallerUrl");var hash=Scalar(installer,"InstallerSha256");
            if(installerLocale!=locale || !Uri.TryCreate(url,UriKind.Absolute,out var uri) || !InstallerLinkPolicy.IsSafeHttps(uri)
                || hash.Length!=64 || hash.Any(character=>!Uri.IsHexDigit(character)))return null;
            return new(architecture,type,Inherited(installer,root,"Scope","unknown"),installerLocale,url,hash.ToUpperInvariant(),
                Identifiers(installer,root,"ProductCode"),Identifiers(installer,root,"PackageFamilyName"),Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(yaml))));
        }
        catch(Exception error)when(error is YamlException or ArgumentException){return null;}
    }
    private static YamlMappingNode? ReadManifest(ReleaseMetadata release,string yaml)
    {
        if(release.SourceId!=ManifestResolver.PublicSourceId || yaml.Length>2_000_000)return null;
        var stream=new YamlStream();stream.Load(new StringReader(yaml));
        return stream.Documents.Count==1 && stream.Documents[0].RootNode is YamlMappingNode root
            && Scalar(root,"PackageIdentifier")==release.PackageId && Scalar(root,"PackageVersion")==release.Version
            && Scalar(root,"Channel")==release.Channel && Scalar(root,"ManifestType") is "installer" or "singleton"?root:null;
    }
    private static IEnumerable<YamlMappingNode> Installers(YamlMappingNode root)=>root.Children.TryGetValue(new YamlScalarNode("Installers"),out var node)
        && node is YamlSequenceNode sequence?sequence.Children.OfType<YamlMappingNode>():[];
    private static string[] Identifiers(YamlMappingNode installer,YamlMappingNode root,string field)
    {
        var values=new List<string>{Inherited(installer,root,field,"")};
        var owner=installer.Children.ContainsKey(new YamlScalarNode("AppsAndFeaturesEntries"))?installer:root;
        if(owner.Children.TryGetValue(new YamlScalarNode("AppsAndFeaturesEntries"),out var node) && node is YamlSequenceNode entries)
            values.AddRange(entries.Children.OfType<YamlMappingNode>().Select(entry=>Scalar(entry,field)));
        return values.Where(value=>!string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    private static string Inherited(YamlMappingNode child,YamlMappingNode root,string key,string fallback)=>Scalar(child,key) is {Length:>0} own?own:Scalar(root,key) is {Length:>0} inherited?inherited:fallback;
    private static string Scalar(YamlMappingNode node,string key)=>node.Children.TryGetValue(new YamlScalarNode(key),out var value) && value is YamlScalarNode scalar?scalar.Value??"":"";
    public static bool MatchesReviewedInstallation(AppRow row,FreshInstalledUpdateFacts facts) => facts.IdentifiersMatch
        && facts.Version == row.Installed.InstalledVersion && facts.Channel == row.Installed.Channel
        && facts.Scope is "user" or "machine" && (facts.Scope == row.Installed.Scope
            || row.Installed.Scope is null && facts.Scope == "user" && row.Installed.InstallerType == "msix" && !string.IsNullOrWhiteSpace(row.Installed.PackageFamilyName))
        && facts.Scope == row.Catalog.Latest?.Scope
        && facts.Architecture is "unknown" or "x86" or "x64" or "arm64" or "neutral"
        && (row.Installed.Architecture is null || row.Installed.Architecture == facts.Architecture)
        && IsSupportedInstallerType(facts.InstallerType)
        && (string.IsNullOrWhiteSpace(row.Installed.InstallerType) || row.Installed.InstallerType == facts.InstallerType);
    // Mirrors the compatibility sets in pinned WinGet 1.29 ManifestCommon.cpp.
    // Unknown/portable/store/font are deliberately not executable routes here.
    public static IReadOnlyList<string> CompatibleInstallerTypes(string installedType) => installedType switch
    {
        "exe" => ["exe", "inno", "nullsoft", "burn"],
        "inno" => ["inno", "exe", "nullsoft", "burn"],
        "nullsoft" => ["nullsoft", "exe", "inno", "burn"],
        "burn" => ["burn", "exe", "inno", "nullsoft"],
        "msi" => ["msi", "wix"],
        "wix" => ["wix", "msi"],
        "msix" => ["msix"],
        _ => []
    };
    public static bool InstallerTypesCompatible(string installedType,string selectedType) => CompatibleInstallerTypes(installedType).Contains(selectedType,StringComparer.Ordinal);
    public static bool IsSupportedInstallerType(string type) => CompatibleInstallerTypes(type).Count > 0;
    public static bool CanAcceptReviewedSource(IReadOnlyList<UpdateAgreement> reviewed,IReadOnlyList<UpdateAgreement> current) => reviewed.SequenceEqual(current);
}
public sealed class AppUpdateMonitorLifetime
{
    public bool HoldsProcess {get;private set;}
    public void MonitorClosed(bool operationActive)=>HoldsProcess=operationActive;
    public void NativeOperationCompleted()=>HoldsProcess=false;
}
