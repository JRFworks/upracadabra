using Microsoft.Win32;
using System.Diagnostics;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Inventory;

namespace Upracadabra.Platform.Windows.AppUpdates;

internal static class DesktopUpgradeGuard
{
    internal static bool Busy(string id, Func<string, bool> running)
    {
        string[] names = id switch
        {
            "Git.Git" => ["git", "git-bash", "git-cmd", "git-gui", "gitk", "git-lfs", "git-remote-https", "mintty"],
            "Bitwarden.Bitwarden" => ["Bitwarden"],
            "Oracle.VirtualBox" => ["VirtualBox", "VirtualBoxVM", "VBoxHeadless", "VBoxSDL", "VBoxSVC", "VBoxManage", "VBoxWebSrv"],
            _ => throw new InvalidOperationException("Unsupported desktop product.")
        };
        return names.Any(running);
    }

    internal static void RequireReady(string id, InstalledApp app, MsiUpgradeIdentity? msi)
    {
        if (id=="Notepad++.Notepad++" && Running("notepad++")) throw new DesktopUpgradeBusyException(id);
        if (!DesktopUpgrade.Applies(id)) return;
        if (Busy(id, Running)) throw new DesktopUpgradeBusyException(id);
        if (id != "Oracle.VirtualBox") return;
        if (!DesktopUpgrade.SameVirtualBox(msi, app) ||
            MsiUpgradeIdentityReader.RelatedInstalledCount(DesktopUpgrade.VirtualBoxFamily) != 1)
            throw new InvalidOperationException("VirtualBox installation could not be verified. Use Oracle’s update page.");
        // WinGet may not add dependencies on this path. The reviewed Oracle
        // installer depends on the existing x64 Visual C++ v14 runtime.
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var runtime = machine.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64", false);
            if (runtime?.GetValue("Installed") is 1 && runtime.GetValue("Major") is 14) return;
        }
        throw new InvalidOperationException("Check the Microsoft Visual C++ x64 runtime before updating VirtualBox.");
    }

    private static bool Running(string name)
    {
        var processes = Process.GetProcessesByName(name);
        try { return processes.Length != 0; }
        finally { foreach (var p in processes) p.Dispose(); }
    }
}
