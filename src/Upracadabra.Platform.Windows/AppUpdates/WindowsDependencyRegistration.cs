using System.Security.Principal;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Refresh;
namespace Upracadabra.Platform.Windows.AppUpdates;
// Windows OS registration only. This reader never activates Microsoft.Management.Deployment.
public sealed class WindowsDependencyRegistration
{
 private readonly ProviderWorkLimiter work=new(1);
 public string UserSid {get;}=WindowsIdentity.GetCurrent().User?.Value??throw new InvalidOperationException("Initiating user SID unavailable.");
 public Task<IReadOnlyList<DependencyRegistration>> ReadAsync(UpdaterDependencyTarget target,CancellationToken ct)
 =>work.InvokeAsync<IReadOnlyList<DependencyRegistration>>(token=>
 {
  if(WindowsIdentity.GetCurrent().User?.Value!=UserSid)throw new InvalidOperationException("Initiating user changed.");
  var matches=new List<DependencyRegistration>();var count=0;
  foreach(var package in new global::Windows.Management.Deployment.PackageManager().FindPackagesForUser(UserSid))
  {
   token.ThrowIfCancellationRequested();if(++count>4096)throw new InvalidOperationException("OS registration budget exceeded.");
   var id=package.Id;if(!id.FamilyName.Equals(target.Family,StringComparison.OrdinalIgnoreCase))continue;
   var version=id.Version;
   matches.Add(new(UserSid,id.FamilyName,id.Name,id.Publisher,id.Architecture.ToString().ToLowerInvariant(),
    $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}",id.FullName,package.Status.VerifyIsOK(),package.Status.IsPartiallyStaged,
    !package.IsFramework&&!package.IsResourcePackage&&!package.IsBundle));
  }
  return Task.FromResult<IReadOnlyList<DependencyRegistration>>(matches);
 },ct,TimeSpan.FromSeconds(5),TimeProvider.System);
}
