using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Platform.Windows.AppUpdates.Elevation;
namespace Upracadabra.Platform.Windows.AppUpdates;

public interface IFirefoxInstallationReader
{
    Task<FirefoxInstallationProof> ReadAsync(InstalledApp app,CancellationToken ct);
    Task<InventorySnapshot> ReadRegistrationsAsync(CancellationToken ct);
    Task<FirefoxReleaseEvidence?> ReadReleaseAsync(InstalledApp app, CancellationToken ct)
        => Task.FromResult<FirefoxReleaseEvidence?>(null);
    void RequireClosed(string root);
}
public sealed class FirefoxInstallationReader : IFirefoxInstallationReader
{
    public Task<InventorySnapshot> ReadRegistrationsAsync(CancellationToken ct)=>new RegistryInventorySource().ReadAsync(ct);
    public Task<FirefoxInstallationProof> ReadAsync(InstalledApp app,CancellationToken ct) =>
        Task.Run(() => Read(app,ct).Installer ?? throw new InvalidOperationException("This Firefox installation supports release checks only."), ct);
    public Task<FirefoxReleaseEvidence?> ReadReleaseAsync(InstalledApp app,CancellationToken ct) =>
        Task.Run(() => Read(app,ct).Release, ct);
    public static bool IsCandidate(InstalledApp app)=>FirefoxReleaseEvidence.Registration(app) is not null || app.Scope=="machine" && app.IdentityEvidence.Any(x=>x.Kind=="registry"&&Regex.IsMatch(x.Key,@"\AMozilla Firefox [0-9.]+ \(x64 en-US\)\z"));
    private static (FirefoxInstallationProof? Installer, FirefoxReleaseEvidence? Release) Read(InstalledApp app,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var witness=RequireRegistrationWitnesses(app);
        var root=JournalFileAccess.NormalizeLocalRoot(witness.PayloadRoot??"");
        var program=Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        if(!root.StartsWith(program+"\\",StringComparison.OrdinalIgnoreCase)||root.Contains('"'))throw new InvalidOperationException("Firefox is outside protected Program Files.");
        using var ancestry=JournalFileAccess.AcquireRoot(root,false);
        RequireProtected(root,program);
        RequireRegistration(witness,root);
        var duplicates=ReadRootRegistrations(root);
        if(duplicates.Length!=1||duplicates[0].Key!=witness.Key||duplicates[0].View!=witness.View)throw new InvalidOperationException("Firefox has conflicting root registrations.");
        using var executable=JournalFileAccess.OpenVendorFile(ancestry,"firefox.exe");
        if(executable.Length is <4096 or >20_000_000)throw new IOException("Unexpected Firefox executable.");
        using(var pe=new PEReader(executable,PEStreamOptions.LeaveOpen))if(pe.PEHeaders.CoffHeader.Machine!=System.Reflection.PortableExecutable.Machine.Amd64)throw new InvalidOperationException("Firefox PE architecture disagrees.");
        executable.Position=0;var exeHash=Convert.ToHexString(SHA256.HashData(executable));
        if(!MozillaAuthenticode.Verify(Path.Combine(root,"firefox.exe"))||FileVersionInfo.GetVersionInfo(Path.Combine(root,"firefox.exe")).ProductVersion!=app.InstalledVersion)throw new InvalidOperationException("Firefox executable version or publisher is unverified.");
        using var prefs=JournalFileAccess.AcquireRoot(Path.Combine(root,"defaults","pref"),false);
        RequireProtected(prefs.Path,program);
        var channel=ReadText(prefs,"channel-prefs.js",16384);
        // Vendor-owned channel file permits comments and exactly this literal setting.
        FirefoxCustomSettings.RequireReleaseChannel(channel);
        var mar=ReadText(ancestry,"update-settings.ini",16384);
        FirefoxCustomSettings.RequireReleaseMar(mar);
        var custom=new List<string>();
        var files=Directory.GetFileSystemEntries(prefs.Path).Order(StringComparer.Ordinal).Take(17).ToArray();
        if(files.Length>16)throw new InvalidOperationException("Firefox preferences exceed supported budget.");
        foreach(var path in files)
        {
            var name=Path.GetFileName(path);if(name=="channel-prefs.js")continue;
            if(!name.EndsWith(".js",StringComparison.Ordinal)||custom.Count!=0)throw new InvalidOperationException("Unsupported Firefox default preferences.");
            var bootstrap=ReadText(prefs,name,65536);var cfg=FirefoxCustomSettings.Bootstrap(bootstrap);var text=ReadText(ancestry,cfg,65536);
            FirefoxCustomSettings.RequireConfiguration(text);
            custom.Add(name+":"+Hash(bootstrap));custom.Add(cfg+":"+Hash(text));
        }
        RequireNoPolicies(root);
        if (witness.Key == FirefoxReleaseEvidence.Key)
        {
            // A signed standard installation and both release-channel files
            // are enough to compare. No installer settings or user profile access.
            if (custom.Count != 0) throw new InvalidOperationException("Custom channel configuration.");
            ct.ThrowIfCancellationRequested();
            return (null, new(UpdatePlanningRequest.Fingerprint(app), exeHash));
        }
        var locale=ReadLocale(ancestry);
        var agent=ReadAgent(root,ancestry);
        var pins=FirefoxPinEvidence.Read();
        var proof=new FirefoxInstallationProof(UpdatePlanningRequest.Fingerprint(app with{FirefoxInstallation=null}),root,JournalFileAccess.DirectoryIdentity(ancestry),JournalFileAccess.Identity(executable.SafeFileHandle),exeHash,app.InstalledVersion!,"x64",locale,
            Hash(channel),Hash(mar),FirefoxVendorPolicy.Fingerprint(new {Policy="absent-v1",pins,locale,agent.Id,agent.Choice}),agent.Id,agent.Choice,agent.TaskHash,FirefoxVendorPolicy.Fingerprint(custom)) { LauncherTelemetry=ReadLauncherTelemetry(root) };
        if(!proof.Binds(app))throw new InvalidOperationException("Firefox physical evidence is incomplete.");
        ct.ThrowIfCancellationRequested();return (proof, null);
    }
    internal static InstalledIdentityEvidence RequireRegistrationWitnesses(InstalledApp app)
    {
        if (FirefoxReleaseEvidence.HasKey(app))
            return FirefoxReleaseEvidence.Registration(app)
                ?? throw new InvalidOperationException("Firefox registration witnesses disagree.");
        if(!IsCandidate(app)||app.ConflictingVersions||app.IdentityEvidenceIncomplete||app.HasConflictingKnownChannels||app.Channel is not (null or "")||app.Architecture is not (null or "x64"))throw new InvalidOperationException("Firefox release installation is unresolved.");
        var witnesses=app.IdentityEvidence.Where(x=>x.Kind=="registry").ToArray();
        if(witnesses.Length!=1||witnesses[0] is not {Scope:"machine",View:"64"} witness||witness.Version!=app.InstalledVersion||witness.Key!=$"Mozilla Firefox {app.InstalledVersion} (x64 en-US)")throw new InvalidOperationException("Firefox registration is ambiguous.");
        if(app.IdentityEvidence.Any(w=>w!=witness&&(w.Kind!="winget-arp"||w.Key!=@"ARP\Machine\X64\"+witness.Key||w.Scope!="machine"||w.Version!=witness.Version||w.Publisher!=witness.Publisher))
            ||app.PackageFamilyName is not null||app.ProductCode is not null&&!app.ProductCode.Equals(witness.Key,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Firefox registration witnesses disagree.");
        return witness;
    }
    internal static void RequireProtected(string path,string program)
    {
        for(var current=new DirectoryInfo(path);current is not null&&current.FullName.Length>=program.Length;current=current.Parent)
            if(!WindowsProcessIdentity.Protected(current.GetAccessControl()))throw new IOException("Vendor ancestry is writable by an unprivileged account.");
        foreach(var file in new DirectoryInfo(path).EnumerateFiles())
            if((file.Attributes&FileAttributes.ReparsePoint)!=0||!WindowsProcessIdentity.Protected(file.GetAccessControl()))throw new IOException("Vendor file protection is unresolved.");
    }
    private static void RequireRegistration(InstalledIdentityEvidence w,string root)
    {
        using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);
        using var key=machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\"+w.Key,false);
        string? Value(string name)=>key?.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        if(key is null||Value("DisplayVersion")!=w.Version||Value("DisplayName")!=w.Name||Value("Publisher")!=w.Publisher||JournalFileAccess.NormalizeLocalRoot(Value("InstallLocation")??"")!=root||key.GetValue("SystemComponent") is int value&&value!=0)throw new InvalidOperationException("Original Firefox registration changed.");
    }
    internal static InstalledIdentityEvidence[] ReadRootRegistrations(string root)
    {
        var result=new List<InstalledIdentityEvidence>();
        foreach(var hive in new[]{RegistryHive.LocalMachine,RegistryHive.CurrentUser})foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
        {
            using var basis=RegistryKey.OpenBaseKey(hive,view);using var uninstall=basis.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",false);
            if(uninstall is null)continue;
            var names=uninstall.GetSubKeyNames();if(names.Length>10000)throw new IOException("Registration budget exceeded.");
            foreach(var name in names)
            {
                using var key=uninstall.OpenSubKey(name,false);if(key is null)throw new IOException("Registration changed during read.");
                var path=key.GetValue("InstallLocation",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                if(path?.TrimEnd('\\').Equals(root,StringComparison.OrdinalIgnoreCase)!=true)continue;
                result.Add(new("registry",name,key.GetValue("DisplayName") as string??"",key.GetValue("Publisher") as string??"",key.GetValue("DisplayVersion") as string,hive==RegistryHive.LocalMachine?"machine":"user",view==RegistryView.Registry64?"64":"32",PayloadRoot:path));
            }
        }
        return result.ToArray();
    }
    private static void RequireNoPolicies(string root)
    {
        // Custom distribution/policy cases remain official-page-only. Never read profiles.
        if(Directory.Exists(Path.Combine(root,"distribution"))||File.Exists(Path.Combine(root,"distribution")))throw new InvalidOperationException("Custom Firefox distribution is unsupported.");
        foreach(var hive in new[]{RegistryHive.LocalMachine,RegistryHive.CurrentUser})foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
        {using var basis=RegistryKey.OpenBaseKey(hive,view);using var policy=basis.OpenSubKey(@"SOFTWARE\Policies\Mozilla\Firefox",false);if(policy is not null)throw new InvalidOperationException("Enterprise Firefox policy requires its supported manager.");}
    }
    private static string ReadLocale(JournalFileAccess.RootLease root)
    {
        using var file=JournalFileAccess.OpenVendorFile(root,"omni.ja");if(file.Length is <=0 or >150_000_000)throw new IOException("Firefox locale archive exceeds budget.");
        using var zip=new ZipArchive(file,ZipArchiveMode.Read,true);if(zip.Entries.Count>30000)throw new IOException("Firefox locale archive exceeds budget.");
        var entries=zip.Entries.Where(x=>x.FullName=="res/multilocale.txt").ToArray();
        if(entries.Length!=1||entries[0].Length is <=0 or >64)throw new IOException("Firefox locale is ambiguous.");
        using var stream=entries[0].Open();using var reader=new StreamReader(stream,new UTF8Encoding(false,true));var locale=reader.ReadToEnd().Trim();
        return locale=="en-US"?locale:throw new InvalidOperationException("Firefox locale is unsupported.");
    }
    internal readonly record struct LauncherRegistryResult(int OpenStatus,int QueryStatus,uint Type,uint Length,byte[] Data);
    internal static FirefoxLauncherTelemetryProof ReadLauncherTelemetry(string root,Func<RegistryView,string,LauncherRegistryResult>? query=null)
    {
        query??=QueryLauncherTelemetry;
        var name=Path.Combine(root,"firefox.exe")+"|Telemetry";
        return RequireLauncherTelemetry(ParseLauncherTelemetry(query(RegistryView.Registry64,name)),ParseLauncherTelemetry(query(RegistryView.Registry32,name)));
    }
    private static LauncherRegistryResult QueryLauncherTelemetry(RegistryView view,string name)
    {
        using var user=RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,view);
        // Query only this executable's mirror in this user's exact key. Never resize or retry a changing value.
        var openStatus=RegOpenKeyEx(user.Handle,@"SOFTWARE\Mozilla\Firefox\Launcher",0,0x0001|(int)view,out var key);
        using(key)
        {
            if(openStatus!=0)return new(openStatus,0,0,0,[]);
            var data=new byte[4];uint length=4;
            var queryStatus=RegQueryValueEx(key,name,IntPtr.Zero,out var type,data,ref length);
            return new(openStatus,queryStatus,type,length,data);
        }
    }
    internal static FirefoxLauncherTelemetryState ParseLauncherTelemetry(LauncherRegistryResult result)
    {
        // ERROR_FILE_NOT_FOUND / ERROR_PATH_NOT_FOUND explicitly establish a missing key.
        if(result.OpenStatus is 2 or 3)return FirefoxLauncherTelemetryState.Absent;
        if(result.OpenStatus!=0)throw new InvalidOperationException("Firefox launcher telemetry key is unreadable.");
        // Only ERROR_FILE_NOT_FOUND establishes a missing value; all other query statuses fail closed.
        if(result.QueryStatus==2)return FirefoxLauncherTelemetryState.Absent;
        if(result.QueryStatus!=0||result.Type!=4||result.Length!=4||result.Data is not {Length:4})
            throw new InvalidOperationException("Firefox launcher telemetry observation is unreadable or unsupported.");
        return ParseLauncherTelemetry(BinaryPrimitives.ReadInt32LittleEndian(result.Data),RegistryValueKind.DWord);
    }
    internal static FirefoxLauncherTelemetryState ParseLauncherTelemetry(object? value,RegistryValueKind? kind) =>
        kind==RegistryValueKind.DWord && value is int flag && flag is 0 or 1
            ? flag==0?FirefoxLauncherTelemetryState.Disabled:FirefoxLauncherTelemetryState.Enabled
            : throw new InvalidOperationException("Firefox launcher telemetry observation is unreadable or unsupported.");
    [DllImport("advapi32.dll",EntryPoint="RegOpenKeyExW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int RegOpenKeyEx(SafeRegistryHandle key,string subKey,uint options,int desiredAccess,out SafeRegistryHandle result);
    [DllImport("advapi32.dll",EntryPoint="RegQueryValueExW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int RegQueryValueEx(SafeRegistryHandle key,string valueName,IntPtr reserved,out uint type,[Out] byte[] data,ref uint length);
    internal static FirefoxLauncherTelemetryProof RequireLauncherTelemetry(FirefoxLauncherTelemetryState registry64,FirefoxLauncherTelemetryState registry32)
    {
        var proof=new FirefoxLauncherTelemetryProof(registry64,registry32);
        return proof.IsBounded?proof:throw new InvalidOperationException("Firefox launcher telemetry registry views conflict.");
    }
    private static (string Id,int Choice,string TaskHash) ReadAgent(string root,JournalFileAccess.RootLease lease)
    {
        using var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64);using var ids=machine.OpenSubKey(@"SOFTWARE\Mozilla\Firefox\TaskBarIDs",false);
        var id=ids?.GetValue(root,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        if(id is null||!Regex.IsMatch(id,@"\A[A-F0-9]{16}\z"))throw new InvalidOperationException("Firefox agent identity is unknown.");
        int? choice=null;
        foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
        {using var user=RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,view);using var settings=user.OpenSubKey(@"SOFTWARE\Mozilla\Firefox\Installer\"+id,false);if(settings?.GetValue("DidRegisterDefaultBrowserAgent") is not int value||value is not (0 or 1)||settings.GetValueKind("DidRegisterDefaultBrowserAgent")!=RegistryValueKind.DWord||choice is not null&&choice!=value)throw new InvalidOperationException("Firefox agent registration is unknown or conflicting.");choice=value;}
        var type=Type.GetTypeFromProgID("Schedule.Service")??throw new InvalidOperationException("Task Scheduler unavailable.");
        dynamic service=Activator.CreateInstance(type)!;
        try
        {
            service.Connect();dynamic folder=service.GetFolder(@"\Mozilla");dynamic tasks=folder.GetTasks(1);dynamic? owned=null;
            try
            {
                if((int)tasks.Count>256)throw new InvalidOperationException("Mozilla task budget exceeded.");
                for(var i=1;i<=(int)tasks.Count;i++){dynamic candidate=tasks.Item(i);if((string)candidate.Name=="Firefox Default Browser Agent "+id)owned=candidate;else Marshal.FinalReleaseComObject(candidate);}
                if(choice==0){if(owned is not null)throw new InvalidOperationException("Firefox registration 0 conflicts with an existing task.");return(id,0,Hash("absent"));}
                if(owned is null||!(bool)owned.Enabled)throw new InvalidOperationException("The recorded Firefox task is missing or disabled.");
                string xml=owned.Xml;if(xml.Length>65536)throw new InvalidOperationException("Firefox task exceeds budget.");
                using var reader=XmlReader.Create(new StringReader(xml),new(){DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=65536});var doc=XDocument.Load(reader);var ns=doc.Root!.Name.Namespace;
                var actions=doc.Root.Element(ns+"Actions")?.Elements().ToArray();
                if(actions?.Length!=1||actions[0].Name!=ns+"Exec"||actions[0].Element(ns+"Command")?.Value!=Path.Combine(root,"default-browser-agent.exe")||!ValidAgentArguments(actions[0].Element(ns+"Arguments")?.Value,id))throw new InvalidOperationException("Firefox task ownership is unproven.");
                using var agent=JournalFileAccess.OpenVendorFile(lease,"default-browser-agent.exe");if(!MozillaAuthenticode.Verify(Path.Combine(root,"default-browser-agent.exe")))throw new InvalidOperationException("Firefox agent signer is unverified.");
                // Trigger timestamps are deliberately bound before review, but allowed to reset after the supported installer.
                return(id,1,Hash(xml));
            }
            finally{if(owned is not null)Marshal.FinalReleaseComObject(owned);Marshal.FinalReleaseComObject(tasks);Marshal.FinalReleaseComObject(folder);}
        }
        finally{Marshal.FinalReleaseComObject(service);}
    }
    public static bool ValidAgentArguments(string? arguments,string id) => Regex.IsMatch(id,@"\A[A-F0-9]{16}\z")
        && (arguments=="do-task "+id||arguments=="do-task \""+id+"\"");
    public void RequireClosed(string root)=>FirefoxProcessGuard.RequireClosed(root);
    private static string ReadText(JournalFileAccess.RootLease root,string name,int max)
    {using var file=JournalFileAccess.OpenVendorFile(root,name);if(file.Length>max)throw new IOException("Firefox settings exceed budget.");var bytes=new byte[(int)file.Length];file.ReadExactly(bytes);return new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF');}
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
public sealed class FirefoxEnrichedInventory(IInventoryReader inner,IFirefoxInstallationReader? reader=null):IInventoryReader
{
    private readonly IFirefoxInstallationReader reader=reader??new FirefoxInstallationReader();
    public async Task<InventorySnapshot> ReadAsync(CancellationToken ct)
    {
        var snapshot=await inner.ReadAsync(ct);var apps=new List<InstalledApp>();
        foreach(var app in snapshot.Apps)
        {
            if(!FirefoxInstallationReader.IsCandidate(app)){apps.Add(app);continue;}
            try
            {
                apps.Add(FirefoxReleaseEvidence.HasKey(app)
                    ? app with { FirefoxRelease = await reader.ReadReleaseAsync(app,ct), FirefoxInstallation = null }
                    : app with { FirefoxInstallation = await reader.ReadAsync(app,ct) });
            }
            catch(OperationCanceledException){throw;}
            catch(Exception error)when(error is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Security.SecurityException or System.Security.Cryptography.CryptographicException or COMException or XmlException){apps.Add(app);}
        }
        return snapshot with{Apps=apps};
    }
}
