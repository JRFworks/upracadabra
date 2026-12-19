using System.IO;
using System.Reflection;
using System.Text.Json;
using Microsoft.Management.Deployment;
using Upracadabra.Core.Catalog;
using Upracadabra.Platform.Windows.AppUpdates;
namespace Upracadabra.App;

// Explicit read-only characterization probe; never constructs production journal/executor composition.
internal static class NativeCatalogLifetimeDiagnostic
{
    internal static int Run(string directory)
    {
        using var mutex=new Mutex(false,@"Local\JRF.Upracadabra.Instance");
        var acquired=false;try{acquired=mutex.WaitOne(0);}catch(AbandonedMutexException){acquired=true;}
        try{return RunAsync(directory,acquired).GetAwaiter().GetResult();}
        finally{if(acquired)mutex.ReleaseMutex();}
    }
    private static async Task<int> RunAsync(string directory,bool acquired)
    {
        Directory.CreateDirectory(directory);
        var checks=new List<object>();var passed=true;
        try
        {
            if(!acquired)throw new InvalidOperationException("Close Upracadabra before this read-only diagnostic.");
            var inventory=await App.CreateInventoryReader().ReadAsync(default);
            var apps=inventory.Apps.Where(x=>x.PackageFamilyName?.Equals("Claude_pzs8sxrjxfjjc",StringComparison.OrdinalIgnoreCase)==true
                ||x.Name.StartsWith("IrfanView",StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if(apps.Length!=2)throw new InvalidOperationException("The two owner-known read-only samples are not uniquely available.");
            var method=typeof(WinGetAppUpdateBackend).GetMethod("FindLocalInstallationAsync",BindingFlags.Static|BindingFlags.NonPublic)!;
            foreach(var app in apps.Concat(apps.Reverse()))
            {
                try
                {
                    var manager=new PackageManager();
                    var row=new AppRow(app,new(MatchConfidence.None,CheckOutcome.Success,null,VersionRelation.Unknown,DateTimeOffset.UtcNow,"Read-only lifetime sample"),AppStatus.Unmatched,false);
                    var task=(Task)method.Invoke(null,[manager,row,CancellationToken.None,null])!;
                    await task;
                    var local=task.GetType().GetProperty("Result")!.GetValue(task)!;
                    // Drop all helper locals and force the COM owner lifetime boundary.
                    task=null!;
                    GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                    await Task.Delay(50);
                    var version=local.GetType().GetProperty("Version")!.GetValue(local)?.ToString();
                    if(version!=app.InstalledVersion)throw new InvalidOperationException("Read-back differs from exact inventory.");
                    checks.Add(new{App=app.Name,Version=version,Passed=true});
                    GC.KeepAlive(manager);
                }
                catch(Exception error){passed=false;checks.Add(new{App=app.Name,Passed=false,Error=error.ToString()});}
            }
        }
        catch(Exception error){passed=false;checks.Add(new{Passed=false,Error=error.ToString()});}
        File.WriteAllText(Path.Combine(directory,"native-catalog-lifetime.json"),JsonSerializer.Serialize(new{Passed=passed,Checks=checks,
            InstallerCalls=0,JournalAccess=false,SourceAgreementAcceptance=false},new JsonSerializerOptions{WriteIndented=true}));
        return passed?0:1;
    }
}
