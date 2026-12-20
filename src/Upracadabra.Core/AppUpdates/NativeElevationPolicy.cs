using Upracadabra.Core.Inventory;
using Upracadabra.Core.Catalog;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Core;
namespace Upracadabra.Core.AppUpdates;
public static class NativeElevationPolicy
{
 // Known packaged service. Exclude from individual and batch review even
 // before WinGet can supply a release manifest. Keep the detection result.
 public static bool NeedsWindowsServicing(ReleaseMetadata? release) =>
     release?.SourceId == ManifestResolver.PublicSourceId &&
     string.Equals(release.PackageId, "Microsoft.WSL", StringComparison.OrdinalIgnoreCase);

 public static bool NeedsExternalUpdate(InstalledApp installed, ReleaseMetadata target, string yaml) =>
     NeedsWindowsServicing(target) || RequiresAdministrator(installed, target, yaml);

 public static bool RequiresAdministrator(InstalledApp installed,ReleaseMetadata target,string yaml)
 {
  if(target.SourceId!=ManifestResolver.PublicSourceId||yaml.Length>2_000_000)return false;
  try
  {
   var stream=new YamlStream();stream.Load(new StringReader(yaml));
   if(stream.Documents.Count!=1||stream.Documents[0].RootNode is not YamlMappingNode root
    ||Value(root,"PackageIdentifier")!=target.PackageId||Value(root,"PackageVersion")!=target.Version||Value(root,"Channel")!=target.Channel
    ||Value(root,"ManifestType") is not ("installer" or "singleton")||Find(root,"Installers") is not YamlSequenceNode installers)return false;
   var candidates=new List<bool>();
   foreach(var item in installers.Children.OfType<YamlMappingNode>())
   {
    string Field(string key)=>Find(item,key)is {} node?Scalar(node):Value(root,key);
    var type=Field("InstallerType");var scope=Field("Scope");var arch=Field("Architecture");
    if(type!=installed.InstallerType||installed.Architecture is not null&&arch!=installed.Architecture
     ||scope.Length>0&&scope!=installed.Scope)continue;
    if(type=="msix"&&(string.IsNullOrEmpty(installed.PackageFamilyName)||!string.Equals(Field("PackageFamilyName"),installed.PackageFamilyName,StringComparison.OrdinalIgnoreCase)))continue;
    var requirement=Field("ElevationRequirement");
    if(requirement is "elevationProhibited" or "elevatesSelf"){candidates.Add(false);continue;}
    var capabilities=Find(item,"RestrictedCapabilities")??Find(root,"RestrictedCapabilities");
    candidates.Add(requirement=="elevationRequired"||type=="msix"&&capabilities is YamlSequenceNode list&&list.Children.Select(Scalar).Any(x=>x is "packagedServices" or "localSystemServices"));
   }
   // Never guess which native variant will be selected when the known facts leave disagreement.
   return candidates.Count>0&&candidates.All(x=>x);
  }
  catch(Exception error)when(error is YamlException or ArgumentException or InvalidOperationException){return false;}
 }
 private static YamlNode? Find(YamlMappingNode map,string key)=>map.Children.TryGetValue(new YamlScalarNode(key),out var value)?value:null;
 private static string Scalar(YamlNode node)=>(node as YamlScalarNode)?.Value??"";
 private static string Value(YamlMappingNode map,string key)=>Find(map,key)is {} value?Scalar(value):"";
}
