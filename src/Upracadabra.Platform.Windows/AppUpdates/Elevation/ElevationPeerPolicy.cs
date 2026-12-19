namespace Upracadabra.Platform.Windows.AppUpdates.Elevation;
public sealed record ElevationPeerFacts(int ProcessId,long CreatedUtcTicks,string UserSid,int SessionId,string ImagePath,bool Elevated,bool ProtectedImage);
public sealed class ElevationIdentityException(string message):Exception(message);
public static class ElevationPeerPolicy
{
 public static void RequireParent(ElevationPeerFacts actual,int pid,long created,ElevationPeerFacts worker)
 {if(actual.ProcessId!=pid||actual.CreatedUtcTicks!=created)throw new ElevationIdentityException("The original update window could not be authenticated.");Validate(actual,worker);}
 public static void RequireWorker(ElevationPeerFacts actual,int pid,long created,ElevationPeerFacts parent)
 {if(actual.ProcessId!=pid||actual.CreatedUtcTicks!=created)throw new ElevationIdentityException("The approved update helper could not be authenticated.");Validate(parent,actual);}
 public static void RequireDependencyParent(ElevationPeerFacts actual,int pid,long created,ElevationPeerFacts worker)
 {if(actual.ProcessId!=pid||actual.CreatedUtcTicks!=created)throw new ElevationIdentityException("Original parent changed.");ValidateDependency(actual,worker);}
 public static void RequireDependencyWorker(ElevationPeerFacts actual,int pid,long created,ElevationPeerFacts parent)
 {if(actual.ProcessId!=pid||actual.CreatedUtcTicks!=created)throw new ElevationIdentityException("Owned worker changed.");ValidateDependency(parent,actual);}
 private static void ValidateDependency(ElevationPeerFacts parent,ElevationPeerFacts worker)
 {if(worker.Elevated)throw new ElevationIdentityException("Dependency worker must use the normal token.");Validate(parent,worker with{Elevated=true});}
 private static void Validate(ElevationPeerFacts parent,ElevationPeerFacts worker)
 {
  if(parent.UserSid!=worker.UserSid)throw new ElevationIdentityException("Administrator approval used a different Windows account. This update was not started.");
  if(parent.ProcessId<=0||worker.ProcessId<=0||parent.ProcessId==worker.ProcessId||parent.CreatedUtcTicks<=0||worker.CreatedUtcTicks<=0
   ||parent.SessionId!=worker.SessionId||parent.Elevated||!worker.Elevated||!parent.ProtectedImage||!worker.ProtectedImage
   ||!string.Equals(parent.ImagePath,worker.ImagePath,StringComparison.OrdinalIgnoreCase))
   throw new ElevationIdentityException("The installed application and its update helper could not be authenticated. No update was started.");
 }
}
