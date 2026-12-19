using System.IO;
using System.Text.Json;
using Microsoft.Management.Deployment;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Platform.Windows.AppUpdates;
namespace Upracadabra.App;

// Activated only by the isolated provider UI diagnostic in the real manifested
// executable. Constructs an inert options object through the production factory;
// no PackageManager or inventory/download/install operation is available here.
internal static class InertNativeOptionsDiagnostic
{
    internal static void Run(IReadOnlyList<AppRow> rows, string directory)
    {
        var cases = new List<object>();
        var path = Path.Combine(directory, "native-sdk-options-checks.json");
        try
        {
            foreach (var row in new[] { rows[0], rows[1], rows[3], rows[4] })
            {
                var review = new AppUpdateReview(row, "Isolated fixture publisher", [], [], false, DateTimeOffset.UtcNow)
                    { SelectionMode = NativeSelectionMode.NativeInstalledAwareV1 };
                var scope = review.Row.Installed.Scope ?? "unknown";
                // This is the production SDK adapter/factory, not a property bag.
                var options = NativeUpdateOptions.Create(scope);
                var architectures = options.AllowedArchitectures.Select(x => x.ToString()).ToArray();
                var expectedScope = scope == "user" ? PackageInstallScope.UserOrUnknown : PackageInstallScope.SystemOrUnknown;
                var passed = architectures.Length == 0 && options.InstallerType == PackageInstallerType.Unknown
                    && options.PackageInstallScope == expectedScope && options.PackageInstallMode == PackageInstallMode.Interactive
                    && !options.AcceptPackageAgreements && !options.Force && !options.AllowHashMismatch
                    && !options.AllowUpgradeToUnknownVersion && !options.BypassIsStoreClientBlockedPolicyCheck
                    && options.SkipDependencies;
                cases.Add(new { Passed = passed, SelectionMode = review.SelectionMode.ToString(), InstalledScope = scope,
                    InstalledArchitecture = review.Row.Installed.Architecture ?? "unknown", AllowedArchitectures = architectures,
                    InstallerType = options.InstallerType.ToString(), Scope = options.PackageInstallScope.ToString(),
                    Mode = options.PackageInstallMode.ToString(), options.AcceptPackageAgreements, options.Force,
                    options.AllowHashMismatch, options.AllowUpgradeToUnknownVersion, options.BypassIsStoreClientBlockedPolicyCheck,
                    options.SkipDependencies });
                if (!passed) throw new InvalidOperationException("The actual SDK options failed the native selection policy check.");
            }
            File.WriteAllText(path, JsonSerializer.Serialize(new { Passed = true, InertProductionSdkOptionsOnly = true,
                InteropAssemblyVersion = typeof(InstallOptions).Assembly.GetName().Version?.ToString(), Cases = cases,
                PackageManagerCalls = 0, InventoryCalls = 0, DownloadCalls = 0, UpdateCalls = 0 }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception error)
        {
            File.WriteAllText(path, JsonSerializer.Serialize(new { Passed = false, InertProductionSdkOptionsOnly = true,
                Cases = cases, Error = error.ToString(), PackageManagerCalls = 0, InventoryCalls = 0, DownloadCalls = 0, UpdateCalls = 0 },
                new JsonSerializerOptions { WriteIndented = true }));
            throw;
        }
    }
}
