using System.Text.Json;
namespace Upracadabra.Core.Catalog;
// Exact catalog ID data; no product-specific branches, versions or update recipes.
public static class OfficialDownloadPages
{
    private static readonly IReadOnlyDictionary<string,string> Pages=Load();
    private static IReadOnlyDictionary<string,string> Load()
    {
        using var input=typeof(OfficialDownloadPages).Assembly.GetManifestResourceStream("Upracadabra.Core.Catalog.Data.official-download-pages.json");
        var entries=input is null?new Dictionary<string,string>():JsonSerializer.Deserialize<Dictionary<string,string>>(input)??[];
        return new Dictionary<string,string>(entries,StringComparer.OrdinalIgnoreCase);
    }
    public static Uri? Find(string sourceId,string packageId)=>sourceId==ManifestResolver.PublicSourceId && Pages.TryGetValue(packageId,out var value)
        && Uri.TryCreate(value,UriKind.Absolute,out var page) && OfficialPagePolicy.IsPageUri(page)?page:null;
}
