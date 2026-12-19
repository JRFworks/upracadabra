using System.Text.Json;
namespace Upracadabra.Core.AppUpdates;
// Authority exists only for the live, explicitly confirmed queue. Copies never widen it.
public sealed class ConfirmedUpdateBatch
{
 private readonly byte[][] frozen;
 private readonly Dictionary<string,byte[]> remaining=new(StringComparer.Ordinal);
 private readonly object gate=new();
 public Guid Id {get;}=Guid.NewGuid();
 public DateTimeOffset ConfirmedAt {get;}=DateTimeOffset.UtcNow;
 public IReadOnlyList<AppUpdateReview> Reviews=>Array.AsReadOnly(frozen.Select(Read).ToArray());
 public ConfirmedUpdateBatch(IReadOnlyList<AppUpdateReview> reviews,DateTimeOffset? confirmedAt=null,Guid? id=null)
 {
  ConfirmedAt=confirmedAt??DateTimeOffset.UtcNow;Id=id??reviews?.FirstOrDefault(x=>x?.MaterialConsent is not null)?.MaterialConsent?.ConfirmationId??Guid.NewGuid();
  if(Id==Guid.Empty||ConfirmedAt>DateTimeOffset.UtcNow.AddSeconds(30)||DateTimeOffset.UtcNow-ConfirmedAt>TimeSpan.FromHours(24))throw new InvalidOperationException("The confirmed batch has expired.");
  if(reviews is null||reviews.Count is <1 or >256)throw new InvalidOperationException("The confirmed batch is empty or too large.");
  if(reviews.Where(x=>x?.MaterialConsent is not null).Select(x=>x.MaterialConsent!.QueueFingerprint).Distinct(StringComparer.Ordinal).Count()>1)throw new InvalidOperationException("Material effects grants belong to different queues.");
  var identities=new HashSet<string>(StringComparer.Ordinal);var bytes=new List<byte[]>();var total=0;
  foreach(var review in reviews)
  {
   if(review is null||review.MaterialConsent is {} privacy&&privacy.ConfirmationId!=Id||review.Row is null||review.Row.Installed is null||review.Row.Catalog is null||review.SourceConsentRequired||review.CreatedAt>ConfirmedAt.AddSeconds(30)||ConfirmedAt-review.CreatedAt>TimeSpan.FromMinutes(5)
    ||!(review.SelectionMode==NativeSelectionMode.NativeInstalledAwareV1&&!FirefoxPrivacyPolicy.BlocksNative(review.Row)&&review.VendorReceipt is null&&review.Row.Catalog.VendorTarget is null&&review.Row.Catalog.Latest?.SourceId==Catalog.ManifestResolver.PublicSourceId || ValidVendor(review))
    ||string.IsNullOrWhiteSpace(review.Row.Installed.Identity)||!identities.Add(Inventory.InstalledInstanceKey.For(review.Row.Installed)))
    throw new InvalidOperationException("This batch needs a fresh, unique native review.");
   if(MaterialEffectsPolicy.Required(review)||review.MaterialConsent is not null)MaterialEffectsPolicy.RequireGrant(review);
   var value=JsonSerializer.SerializeToUtf8Bytes(review);total+=value.Length;
   if(value.Length>524288||total>4_194_304)throw new InvalidOperationException("The confirmed batch evidence is too large.");
   var copy=Read(value);if(copy.Fingerprint!=review.Fingerprint||!remaining.TryAdd(copy.Fingerprint,value))throw new InvalidOperationException("The confirmed review could not be frozen.");bytes.Add(value);
  }
  frozen=bytes.ToArray();
 }
 private static bool ValidVendor(AppUpdateReview review) { try { FirefoxVendorBackend.RequireReview(review);return true; } catch(InvalidOperationException) { return false; } }
 private static AppUpdateReview Read(byte[] value)=>JsonSerializer.Deserialize<AppUpdateReview>(value)??throw new InvalidOperationException("Invalid native review.");
 public AppUpdateReview Claim(string fingerprint)
 {lock(gate){if(!remaining.Remove(fingerprint,out var value))throw new InvalidOperationException("This exact update is not an unused member of the confirmed batch.");return Read(value);}}
}
public interface IConfirmedUpdateBatchBackend { IAsyncDisposable BeginConfirmedBatch(IReadOnlyList<AppUpdateReview> reviews); }
public interface IElevatedUpdateSession:IAsyncDisposable
{
 Task<AppUpdateResult> ApplyAsync(string fingerprint,IProgress<AppUpdateProgress> progress,CancellationToken ct);
}
public sealed class ElevationLaunchRefusedException:Exception;
public sealed class EmptyUpdateBatchScope:IAsyncDisposable
{public static readonly EmptyUpdateBatchScope Instance=new();private EmptyUpdateBatchScope(){}public ValueTask DisposeAsync()=>ValueTask.CompletedTask;}

public sealed class ElevationLaunchFailureException(string message):Exception(message);
