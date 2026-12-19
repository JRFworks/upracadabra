using System.ComponentModel;
using System.IO;
using Upracadabra.Core.Managers;
using Upracadabra.Platform.Windows.AppUpdates;
namespace Upracadabra.Platform.Windows.Managers;
// Selected-root bookkeeping only. No discovery of configs, feeds, scripts or commands.
public sealed class ChocolateyPackageInventoryReader(string root,TimeProvider? timeProvider=null,string scope="machine"):IManagerPackageInventoryReader
{
    public async Task<ManagerPackageInventory> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();var at=(timeProvider??TimeProvider.System).GetUtcNow();var found=false;
        var packages=new List<ManagerPackageObservation>();var warnings=new HashSet<string>(StringComparer.Ordinal);
        ManagerPackageInventory Finish()=>new(packages,warnings.Order(StringComparer.Ordinal),found,at);
        if(scope is not ("user" or "machine")){warnings.Add("The selected manager scope is unknown.");return Finish();}
        try
        {
            using var selected=JournalFileAccess.AcquireRoot(root,false);found=true;
            using var library=JournalFileAccess.AcquireRoot(Path.Combine(selected.Path,"lib"),false);
            var entries=Directory.EnumerateFileSystemEntries(library.Path,"*",SearchOption.TopDirectoryOnly).Take(2049).ToArray();
            if(entries.Length>2048)warnings.Add("The manager package-directory budget was exceeded.");
            foreach(var entry in entries.Take(2048).Order(StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();var id=Path.GetFileName(entry);
                if(!ChocolateyNuspecMetadata.IsPackageId(id)){warnings.Add("Unsupported package-directory names were omitted.");continue;}
                try
                {
                    using var package=JournalFileAccess.AcquireRoot(entry,false);
                    // Presence only; never read marker contents, hooks or saved arguments.
                    var pending=Path.Combine(package.Path,".chocolateyPending");if(File.Exists(pending)||Directory.Exists(pending))continue;
                    await using var file=JournalFileAccess.OpenNuspec(package,id);
                    if(file.Length is <=0 or >ChocolateyNuspecMetadata.MaximumBytes){warnings.Add("Package metadata exceeded the byte budget or was empty.");continue;}
                    var bytes=new byte[(int)file.Length];await file.ReadExactlyAsync(bytes,ct);
                    var observation=ChocolateyNuspecMetadata.Parse(bytes,id,scope,at);
                    if(observation is null)warnings.Add("Some package metadata was malformed or unsupported.");else packages.Add(observation);
                }
                catch(OperationCanceledException){throw;}
                catch(Exception error)when(StorageError(error)){warnings.Add("Some package metadata was unavailable or redirected.");}
            }
        }
        catch(OperationCanceledException){throw;}
        catch(Win32Exception error)when(error.NativeErrorCode is 2 or 3){warnings.Add("The selected manager root or package folder was not found; custom roots were not searched.");}
        catch(Exception error)when(StorageError(error)){warnings.Add("The selected manager root could not be read safely.");}
        return Finish();
    }
    private static bool StorageError(Exception error)=>error is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or InvalidOperationException or NotSupportedException;
}
