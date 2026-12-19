using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
namespace Upracadabra.Core.Managers;
public static class ChocolateyNuspecMetadata
{
    public const int MaximumBytes=1048576;
    private static readonly Regex Id=new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,255}$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    private static readonly Regex Version=new(@"^[0-9]+(?:\.[0-9]+){0,3}(?:-[A-Za-z0-9]+(?:[.-][A-Za-z0-9]+)*)?(?:\+[A-Za-z0-9]+(?:[.-][A-Za-z0-9]+)*)?$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    public static bool IsPackageId(string? id)=>id is not null&&Id.IsMatch(id);
    public static ManagerPackageObservation? Parse(ReadOnlyMemory<byte> bytes,string expectedId,string scope,DateTimeOffset observedAt)
    {
        if(bytes.Length is <=0 or >MaximumBytes||!IsPackageId(expectedId)||scope is not ("user" or "machine")||observedAt==default)return null;
        try
        {
            var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=MaximumBytes};
            var data=bytes.ToArray();
            using(var stream=new MemoryStream(data,false))using(var reader=XmlReader.Create(stream,settings))
                while(reader.Read())if(reader.Depth>32)return null;
            using var input=new MemoryStream(data,false);using var xml=XmlReader.Create(input,settings);var document=XDocument.Load(xml);
            var root=document.Root;if(root is null||root.Name.LocalName!="package")return null;
            var ns=root.Name.Namespace;
            if(ns.NamespaceName is not ("" or "http://schemas.microsoft.com/packaging/2015/06/nuspec.xsd" or "http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd" or "http://schemas.microsoft.com/packaging/2011/08/nuspec.xsd" or "http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd"))return null;
            var metadata=root.Elements(ns+"metadata").ToArray();if(metadata.Length!=1)return null;
            var ids=metadata[0].Elements(ns+"id").ToArray();var versions=metadata[0].Elements(ns+"version").ToArray();
            if(ids.Length!=1||versions.Length!=1||ids[0].HasElements||versions[0].HasElements)return null;
            var id=ids[0].Value.Trim();var version=versions[0].Value.Trim();
            if(!IsPackageId(id)||!id.Equals(expectedId,StringComparison.OrdinalIgnoreCase)||version.Length is <=0 or >256||!Version.IsMatch(version))return null;
            return new("chocolatey",id,version,scope,observedAt);
        }
        catch(Exception error)when(error is XmlException or ArgumentException or InvalidOperationException or DecoderFallbackException or RegexMatchTimeoutException){return null;}
    }
}
