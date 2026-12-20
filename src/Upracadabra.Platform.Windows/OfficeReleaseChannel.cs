using Microsoft.Win32;
using Upracadabra.Core.Providers;

namespace Upracadabra.Platform.Windows;

public static class OfficeReleaseChannel
{
    // A channel published for a different product, a pending channel switch
    // or a policy-managed rollout is not an offer for this installation.
    public static string? ForProduct(string productCode, string installedVersion)
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            const string policy = @"SOFTWARE\Policies\Microsoft\Office\16.0\Common\OfficeUpdate";
            using var machinePolicy = machine.OpenSubKey(policy);
            using var userPolicy = user.OpenSubKey(policy);
            using var cloud = machine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\cloud\office\16.0\Common\officeupdate");
            if (machinePolicy is not null || userPolicy is not null || cloud is not null) return null;
            using var key = machine.OpenSubKey(@"SOFTWARE\Microsoft\Office\ClickToRun\Configuration");
            if (key is null) return null;
            string? Value(string name) => key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString();
            return Confirm(productCode, installedVersion, Value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return null; }
    }

    internal static string? Confirm(string code, string version, Func<string, string?> value)
    {
        string? channel = WindowsPublisherReleases.ChannelIdentifier(value("UpdateChannel"));
        if (channel is null || channel != WindowsPublisherReleases.ChannelIdentifier(value("CDNBaseUrl")) ||
            version != value("VersionToReport") || !string.Equals(value("UpdatesEnabled"), "True", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(value("UpdatePath")) || !string.IsNullOrEmpty(value("TargetVersion"))) return null;
        foreach (var name in new[] { "OfficeMgmtCOM", "UpdateChannelChanged" })
            if (value(name) is { Length: > 0 } flag && flag != "0" && !flag.Equals("False", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = code.Split(" - ", StringSplitOptions.None);
        var products = value("ProductReleaseIds")?.Split(',', StringSplitOptions.TrimEntries);
        return parts.Length == 2 && products?.Count(x => x.Equals(parts[0], StringComparison.OrdinalIgnoreCase)) == 1
            ? channel : null;
    }
}
