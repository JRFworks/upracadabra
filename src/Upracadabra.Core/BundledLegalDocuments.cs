using System.IO;
namespace Upracadabra.Core;
// Offline resource contract shared by the native About host and ordinary tests.
public static class BundledLegalDocuments
{
    private static readonly Lazy<string> license=new(()=>Read("Upracadabra.License.txt"));
    private static readonly Lazy<string> notices=new(()=>Read("Upracadabra.ThirdPartyNotices.txt"));
    private static readonly Lazy<string> privacy=new(()=>Read("Upracadabra.Privacy.md"));
    public static string Privacy=>privacy.Value;
    public static string License=>license.Value;
    public static string ThirdPartyNotices=>notices.Value;
    private static string Read(string name)
    {
        using var stream=typeof(BundledLegalDocuments).Assembly.GetManifestResourceStream(name)
            ??throw new InvalidOperationException("The bundled legal document is missing.");
        using var reader=new StreamReader(stream);return reader.ReadToEnd();
    }
}
