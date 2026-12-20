using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using Upracadabra.Core.AppUpdates;
namespace Upracadabra.Platform.Windows.AppUpdates.Elevation;
public sealed record ElevationBatchEnvelope(Guid Id,DateTimeOffset ConfirmedAt,IReadOnlyList<AppUpdateReview> Reviews);
public sealed record ElevationMessage(string Kind)
{
 public ElevationBatchEnvelope? Batch {get;init;}public string? Fingerprint {get;init;}public AppUpdateProgress? Progress {get;init;}public AppUpdateResult? Result {get;init;}
}
public sealed class ElevationWire(Stream stream):IAsyncDisposable
{
 public const int MaximumFrameBytes=4_194_304;
 private static readonly JsonSerializerOptions Json=new(){MaxDepth=64,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
 private readonly SemaphoreSlim writes=new(1,1);
 public async Task<ElevationMessage?> ReadAsync(CancellationToken ct)
 {
  var header=new byte[4];var first=await stream.ReadAsync(header,ct);if(first==0)return null;
  await stream.ReadExactlyAsync(header.AsMemory(first),ct);var size=BinaryPrimitives.ReadInt32LittleEndian(header);
  if(size is <=0 or >MaximumFrameBytes)throw new InvalidDataException("Invalid helper frame length.");
  var body=new byte[size];await stream.ReadExactlyAsync(body,ct);
  try{using var document=JsonDocument.Parse(body,new(){MaxDepth=64});Unique(document.RootElement);var message=JsonSerializer.Deserialize<ElevationMessage>(body,Json)??throw new InvalidDataException("Missing helper message.");Validate(message);return message;}
  catch(JsonException error){throw new InvalidDataException("Invalid helper message.",error);}
 }
 public async Task SendAsync(ElevationMessage message,CancellationToken ct=default)
 {
  Validate(message);var bytes=JsonSerializer.SerializeToUtf8Bytes(message,Json);if(bytes.Length is <=0 or >MaximumFrameBytes)throw new InvalidDataException("Helper message is too large.");
  var header=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(header,bytes.Length);await writes.WaitAsync(ct);
  try{await stream.WriteAsync(header,ct);await stream.WriteAsync(bytes,ct);await stream.FlushAsync(ct);}finally{writes.Release();}
 }
 private static void Validate(ElevationMessage message)
 {
  var hasFingerprint=message.Fingerprint is {Length:64} text&&text.All(x=>x is >= '0' and <= '9' or >= 'A' and <= 'F');
  var valid=message.Kind switch{
   "begin"=>message.Batch is not null&&message.Fingerprint is null&&message.Progress is null&&message.Result is null,
   "ready" or "cancel" or "close" or "closed" or "ping"=>message.Batch is null&&message.Fingerprint is null&&message.Progress is null&&message.Result is null,
   "apply" or "accepted"=>hasFingerprint&&message.Batch is null&&message.Progress is null&&message.Result is null,
   "progress"=>hasFingerprint&&message.Batch is null&&message.Result is null&&message.Progress is {} p&&Enum.IsDefined(p.Phase)&&p.Phase!=AppUpdatePhase.ApprovalRequested&&(p.Percent is null||double.IsFinite(p.Percent.Value)&&p.Percent>=0&&p.Percent<=100),
   "result"=>hasFingerprint&&message.Result is not null&&message.Batch is null&&message.Progress is null,
   "error"=>message.Result is not null&&message.Batch is null&&message.Fingerprint is null&&message.Progress is null,
   _=>false};
  if(!valid)throw new InvalidDataException("Unsupported helper operation or payload.");
 }
 private static void Unique(JsonElement node)
 {if(node.ValueKind==JsonValueKind.Object){var keys=new HashSet<string>(StringComparer.Ordinal);foreach(var p in node.EnumerateObject()){if(!keys.Add(p.Name))throw new InvalidDataException("Duplicate helper field.");Unique(p.Value);}}else if(node.ValueKind==JsonValueKind.Array)foreach(var child in node.EnumerateArray())Unique(child);}
 public ValueTask DisposeAsync()=>stream.DisposeAsync();
}
