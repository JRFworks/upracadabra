using System.Diagnostics;
using Upracadabra.Platform.Windows.AppUpdates.Elevation;
using Xunit;
namespace Upracadabra.Tests;
public sealed class ElevationLaunchTests
{
#if STORE_PACKAGE
 [Fact]public void OnlyUnelevatedDependencyWorkerMayLaunch()
 {var facts=new ElevationPeerFacts(123,456,"S-1-5-21-1",2,@"C:\Program Files\Upracadabra\Upracadabra.exe",false,true);var id=Guid.Parse("11111111-2222-3333-4444-555555555555");var info=WindowsElevationLauncher.CreateStartInfo(facts,id,new string('A',64));Assert.Equal(facts.ImagePath,info.FileName);Assert.Empty(info.Verb);Assert.False(info.UseShellExecute);Assert.True(info.CreateNoWindow);Assert.Equal(ProcessWindowStyle.Hidden,info.WindowStyle);Assert.Equal(new[]{"--native-dependency-worker","11111111222233334444555555555555","123","456",new string('A',64)},info.ArgumentList);}
 [Fact]public async Task RejectFormerElevationSwitch()=>Assert.NotEqual(0,await WindowsElevatedBatchHost.RunAsync(["--native-elevated-batch","0","1","1",new string('A',64)]));
#else
 [Fact]public void UacLaunchUsesOnlyFixedHeadlessOperationAndOriginalProcessIdentity()
 {var facts=new ElevationPeerFacts(123,456,"S-1-5-21-1",2,@"C:\Program Files\Upracadabra\Upracadabra.exe",false,true);var id=Guid.Parse("11111111-2222-3333-4444-555555555555");var info=WindowsElevationLauncher.CreateStartInfo(facts,id,new string('A',64));Assert.Equal(facts.ImagePath,info.FileName);Assert.Equal("runas",info.Verb);Assert.True(info.UseShellExecute);Assert.Equal(ProcessWindowStyle.Hidden,info.WindowStyle);Assert.Equal(new[]{"--native-elevated-batch","11111111222233334444555555555555","123","456",new string('A',64)},info.ArgumentList);}
#endif
 [Fact]public void WritableOrAlreadyElevatedHostCannotCreateLaunchIntent()
 {var facts=new ElevationPeerFacts(123,456,"S-1-5-21-1",2,Path.Combine(Path.GetTempPath(), "Upracadabra.exe"),false,false);Assert.Throws<ElevationIdentityException>(()=>WindowsElevationLauncher.CreateStartInfo(facts,Guid.NewGuid(),new string('A',64)));Assert.Throws<ElevationIdentityException>(()=>WindowsElevationLauncher.CreateStartInfo(facts with{ProtectedImage=true,Elevated=true},Guid.NewGuid(),new string('A',64)));}
 [Fact]public void LaunchCannotAcceptAnEmptySessionOrMissingParentIdentity()
 {var facts=new ElevationPeerFacts(123,456,"S-1-5-21-1",2,@"C:\Program Files\Upracadabra\Upracadabra.exe",false,true);Assert.Throws<ElevationIdentityException>(()=>WindowsElevationLauncher.CreateStartInfo(facts,Guid.Empty,new string('A',64)));Assert.Throws<ElevationIdentityException>(()=>WindowsElevationLauncher.CreateStartInfo(facts with{ProcessId=0},Guid.NewGuid(),new string('A',64)));}
}
