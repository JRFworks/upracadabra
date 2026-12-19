using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Upracadabra.Core.Inventory;
// An inventory, presentation and queue discriminator. Native action identity and its exact
// fresh evidence remain independently guarded; no architecture is inferred.
public static class InstalledInstanceKey
{
    public static string For(InstalledApp app)
    {
        var scalar = $"{app.Identity}|{app.Scope}|{app.Architecture}";
        var registrations = app.IdentityEvidence
            .Where(x => x.Kind is "registry" or "winget-arp" or "msix" or "winget-msix")
            .Select(x => new { x.Kind, Key = x.Key.ToUpperInvariant(), x.Scope, x.View, FullName = x.FullName?.ToUpperInvariant() })
            .Distinct().OrderBy(x => x.Kind, StringComparer.Ordinal).ThenBy(x => x.Key, StringComparer.Ordinal)
            .ThenBy(x => x.Scope, StringComparer.Ordinal).ThenBy(x => x.View, StringComparer.Ordinal)
            .ThenBy(x => x.FullName, StringComparer.Ordinal).ToArray();
        if (registrations.Length != 0)
            return scalar + "|instance:" + Hash(registrations);
        // WinGet can enumerate a package without a usable ARP/MSIX witness.
        // Keep separate local IDs separate without treating the ID as proof.
        if (app.Origins.Contains("WinGet installed catalog") || app.Origins.Contains("Current-user packages"))
        {
            if (!string.IsNullOrWhiteSpace(app.CatalogPackageId))
                return scalar + "|local:" + Hash(app.CatalogPackageId.ToUpperInvariant());
            // No stable registration is available. Keep differing observations
            // separate, including different versions within the same family.
            return scalar + "|observation:" + Hash(new { app.Name, app.Publisher, app.InstalledVersion,
                app.ProductCode, app.PackageFamilyName, app.InstallerType, app.Channel, app.Origins });
        }
        return scalar;
    }

    private static string Hash<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
}
