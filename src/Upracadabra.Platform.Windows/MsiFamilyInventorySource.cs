using System.Runtime.InteropServices;
using System.Text;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;

namespace Upracadabra.Platform.Windows;

public interface IMsiFamilyApi
{
    string? RelatedProduct(uint index);
    string? ProductProperty(string productCode, string property);
}

public sealed class MsiFamilyInventorySource(IMsiFamilyApi? api = null, TimeSpan? budget = null) : IInventorySource
{
    private static readonly ProviderWorkLimiter Work = new(1);
    private readonly IMsiFamilyApi api = api ?? new WindowsMsiFamilyApi();
    public async Task<InventorySnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        try { return await Work.InvokeAsync(ct => Task.FromResult(Read(ct)), cancellationToken, budget ?? TimeSpan.FromSeconds(5), TimeProvider.System); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error) { return new([], [$"Reviewed MSI family unavailable or budget exceeded (0x{error.HResult:X8}); other inventory retained."], DateTimeOffset.UtcNow); }
    }
    // Only the registered machine product can supply its own icon. No MSI
    // package is opened and no advertised component is requested.
    public static string? MachineIcon(string key, string name, string publisher, string version, IMsiFamilyApi? api = null)
    {
        if (!Guid.TryParseExact(key, "B", out var product) || product == Guid.Empty) return null;
        var code = product.ToString("B").ToUpperInvariant();
        api ??= new WindowsMsiFamilyApi();
        string? Query(string property) => api.ProductProperty(code, property);
        return Query("State") == "5" && Query("InstalledProductName") == name && Query("Publisher") == publisher &&
               Query("VersionString") == version ? Query("ProductIcon") : null;
    }
    private InventorySnapshot Read(CancellationToken token)
    {
        var apps = new List<InstalledApp>(); var warnings = new List<string>(); var seen = new HashSet<string>(StringComparer.Ordinal);
        for (uint index = 0; index <= 256; index++)
        {
            token.ThrowIfCancellationRequested();
            var raw = api.RelatedProduct(index);
            if (raw is null) break;
            if (index == 256) { warnings.Add("Reviewed MSI family candidate limit reached."); break; }
            if (!Guid.TryParse(raw, out var product)) { warnings.Add("Reviewed MSI family returned an invalid product code."); continue; }
            var code = product.ToString("B").ToUpperInvariant();
            if (!seen.Add(code)) { warnings.Add("Reviewed MSI family returned duplicate product codes."); break; }
            // Each query is explicitly machine-context. Related enumeration alone also includes advertised products.
            string? Query(string property) { token.ThrowIfCancellationRequested(); return api.ProductProperty(code, property); }
            if (Query("State") != "5") continue;
            var name = Query("InstalledProductName"); var publisher = Query("Publisher"); var version = Query("VersionString");
            if (name != "KeePassXC" || publisher != "KeePassXC Team" || version is null || version.Length > 512) continue;
            var witness = new InstalledIdentityEvidence("msi", code, name, publisher, version, "machine", UpgradeCode: IndependentIdentityRules.KeePassUpgradeCode, ProductState: 5);
            apps.Add(new($"product:{code}:machine", name, publisher, version, null, "machine", null, ["Reviewed Windows Installer family (machine, installed)"])
                { ProductCode = code, InstallerType = "msi", IdentityEvidence = [witness] });
        }
        token.ThrowIfCancellationRequested(); return new(apps, warnings, DateTimeOffset.UtcNow);
    }
}

// Read-only family enumeration and exact installed-context property queries. No cache/MSI database reads.
internal sealed class WindowsMsiFamilyApi : IMsiFamilyApi
{
    public string? RelatedProduct(uint index)
    {
        var code = new StringBuilder(39);
        var result = MsiEnumRelatedProducts(IndependentIdentityRules.KeePassUpgradeCode, 0, index, code);
        return result == 259 ? null : result == 0 ? code.ToString() : throw new IOException($"MSI family enumeration failed ({result}).");
    }
    public string? ProductProperty(string productCode, string property)
    {
        if (property is not ("State" or "InstalledProductName" or "Publisher" or "VersionString" or "ProductIcon")) throw new ArgumentException("Unreviewed MSI property.");
        var value = new StringBuilder(513); uint size = 513;
        var result = MsiGetProductInfoEx(productCode, null, 4, property, value, ref size);
        if (result == 1605) return null; // Not registered in the machine context.
        if (result != 0 || size > 512) throw new IOException($"MSI installed-context query failed ({result}).");
        return value.ToString();
    }
    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiEnumRelatedProductsW")]
    private static extern uint MsiEnumRelatedProducts(string upgradeCode, uint reserved, uint index, StringBuilder productCode);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, EntryPoint = "MsiGetProductInfoExW")]
    private static extern uint MsiGetProductInfoEx(string productCode, string? userSid, uint context, string property, StringBuilder value, ref uint size);
}
