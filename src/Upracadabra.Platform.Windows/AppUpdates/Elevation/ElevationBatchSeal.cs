using System.Security.Cryptography;
using System.Text.Json;
using Upracadabra.Core.AppUpdates;
namespace Upracadabra.Platform.Windows.AppUpdates.Elevation;
// A public commitment in the fixed runas arguments, not a secret or a general capability.
public static class ElevationBatchSeal
{
 public static ElevationBatchEnvelope Envelope(ConfirmedUpdateBatch batch)=>new(batch.Id,batch.ConfirmedAt,batch.Reviews);
 public static string Digest(ConfirmedUpdateBatch batch)=>Digest(Envelope(batch));
 public static string Digest(ElevationBatchEnvelope envelope)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(envelope)));
 public static bool IsValid(string? value)=>value is{Length:64}&&value.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F');
 public static bool Matches(ElevationBatchEnvelope envelope,string expected)=>IsValid(expected)&&CryptographicOperations.FixedTimeEquals(Convert.FromHexString(expected),Convert.FromHexString(Digest(envelope)));
}
