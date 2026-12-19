using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
namespace Upracadabra.Platform.Windows.AppUpdates;
public interface IDownloadCancellationEnvironment
{Task<bool> IsQuiescentAndUnchangedAsync(UpdateJournalAttempt attempt,CancellationToken ct);}
public sealed class DownloadCancellationProof
{
 internal DownloadCancellationProof(Guid id,string originalHash,string logHash,DateTimeOffset at){AttemptId=id;OriginalHash=originalHash;LogHash=logHash;CheckedAt=at;}
 public Guid AttemptId{get;}public string OriginalHash{get;}public string LogHash{get;}public DateTimeOffset CheckedAt{get;}
}
public sealed class WinGetDownloadCancellationRecovery(FileUpdateAttemptJournal journal,string logRoot,IDownloadCancellationEnvironment environment):IUpdateAttemptRecovery
{
 public string LastReason{get;private set;}="Not checked";
 public async Task<DownloadCancellationProof?> InspectAsync(UpdateJournalReadResult read,CancellationToken ct)
 {
  LastReason="Checking attempt/native state";if(read.State!=UpdateJournalState.NeedsReconciliation||read.Attempts.Count!=1)return null;
  var attempt=read.Attempts[0];
  if(attempt.TerminalAt is not { } terminal||attempt.CompletionEvidence!=UpdateCompletionEvidence.Unknown
   ||attempt.Target.AdapterId!="winget"||attempt.Target.SourceId!=ManifestResolver.PublicSourceId||attempt.Target.ExecutionAuthority!=UpdateExecutionAuthority.NativeInstalledBinding
   ||terminal-attempt.StartedAt>TimeSpan.FromHours(1)||!await environment.IsQuiescentAndUnchangedAsync(attempt,ct))return null;
  LastReason="Checking active record hash";var originalHash=await journal.ReadActiveHashAsync(attempt.Id,ct);if(originalHash is null)return null;
  LastReason="Finding exact native aborted-download log";var matches=new List<string>();
  try
  {
   var localStart=TimeZoneInfo.ConvertTime(attempt.StartedAt,TimeZoneInfo.Local).DateTime;var localEnd=TimeZoneInfo.ConvertTime(terminal,TimeZoneInfo.Local).DateTime;
   using var lease=JournalFileAccess.AcquireRoot(logRoot,false);var names=Directory.EnumerateFiles(lease.Path,"WinGetCOM-*.log",SearchOption.TopDirectoryOnly)
    .Where(path=>DateTime.TryParseExact(Path.GetFileName(path)[10..^4],"yyyy-MM-dd-HH-mm-ss.fff",CultureInfo.InvariantCulture,DateTimeStyles.None,out var when)
     &&when>=localStart.AddSeconds(-1)&&when<=localEnd.AddSeconds(1)).Take(129).ToArray();
   LastReason="Candidate native logs: "+names.Length+"; attempt "+attempt.StartedAt.ToString("O")+" .. "+terminal.ToString("O");if(names.Length!=1)return null; // Any companion in this attempt window makes legacy attribution ambiguous.
   foreach(var path in names)
   {
    await using var file=JournalFileAccess.OpenDiagnosticLog(lease,Path.GetFileName(path));if(file.Length is <=0 or >2097152)return null;
    var bytes=new byte[(int)file.Length];await file.ReadExactlyAsync(bytes,ct);if(bytes[^1]!=10)return null;
    var text=new UTF8Encoding(false,true).GetString(bytes);
    if(IsAbortedDownload(attempt,text))matches.Add(Convert.ToHexString(SHA256.HashData(bytes)));
   }
  }
  catch(OperationCanceledException){throw;}catch(Exception error){LastReason+="; "+error.GetType().Name+" 0x"+error.HResult.ToString("X8");return null;}
  LastReason+="; matching aborted-download logs: "+matches.Count;if(matches.Count!=1||!await environment.IsQuiescentAndUnchangedAsync(attempt,ct))return null;
  LastReason="Exact cancelled download proof validated";return new(attempt.Id,originalHash,matches[0],DateTimeOffset.UtcNow);
 }
 public async Task<bool> TryRecoverAsync(UpdateJournalReadResult read,CancellationToken ct)
 {var proof=await InspectAsync(read,ct);return proof is not null&&(await journal.ArchiveProvenDownloadCancellationAsync(proof,ct)).Recorded;}
 private static bool IsAbortedDownload(UpdateJournalAttempt attempt,string text)
 {
  var caller=false;var download=false;var path=false;var ended=false;var jsonContinuation=false;DateTimeOffset? previous=null;
  var packagePath="\\"+attempt.Target.PackageId+"."+attempt.Target.PackageVersion+"\\";
  foreach(var raw in text.Split('\n'))
  {
   var line=raw.TrimEnd('\r');if(line.Length==0)continue;
   if(jsonContinuation&&line=="  Syntax error: value, object or array expected."){jsonContinuation=false;continue;}
   var parsed=Regex.Match(line,@"\A(?<time>[0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{3}) <[A-Z]> \[[A-Z ]+\] (?<message>.*)\z",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
   if(!parsed.Success||ended||!DateTime.TryParseExact(parsed.Groups["time"].Value,"yyyy-MM-dd HH:mm:ss.fff",CultureInfo.InvariantCulture,DateTimeStyles.None,out var local)
    ||TimeZoneInfo.Local.IsAmbiguousTime(local)||TimeZoneInfo.Local.IsInvalidTime(local))return false;
   var time=new DateTimeOffset(local,TimeZoneInfo.Local.GetUtcOffset(local));
   if(time<attempt.StartedAt.AddSeconds(-1)||time>attempt.TerminalAt!.Value.AddSeconds(1)||previous is { } prior&&time<prior)return false;
   previous=time;var message=parsed.Groups["message"].Value;
   jsonContinuation=message=="Passed in Correlation Vector Json is invalid: ; Error: * Line 1, Column 1";
   if(Regex.IsMatch(message,@"Executing command: (?!download\z)|Starting installer|Executing installer|Installer process|ShellExecute|Download completed",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))return false;
   if(message=="IsCOMCall:1; Caller: Upracadabra.exe"){if(caller||download)return false;caller=true;}
   if(message=="Executing command: download"){if(!caller||download)return false;download=true;}
   if((message.StartsWith("Generated temp download path: ",StringComparison.Ordinal)||message.StartsWith("Downloading to path: ",StringComparison.Ordinal))
    &&message.Contains(packagePath,StringComparison.OrdinalIgnoreCase)){if(!download)return false;path=true;}
   if(message.StartsWith("Terminating context: ",StringComparison.Ordinal))
   {if(!caller||!download||!path||!message.StartsWith("Terminating context: 0x80004004 at ",StringComparison.OrdinalIgnoreCase))return false;ended=true;}
  }
  return caller&&download&&path&&ended;
 }
}
