using Upracadabra.Core.Updates;
using System.IO;
namespace Upracadabra.App.Updates;
// The durable-data lock also excludes another session of the same Windows user.
public sealed class OwnInstanceLease : IDisposable
{
    private readonly FileStream lease;
    public OwnInstanceLease(string dataDirectory)
    { Directory.CreateDirectory(dataDirectory); lease = new FileStream(Path.Combine(dataDirectory, "instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
    public void Dispose() => lease.Dispose();
}
