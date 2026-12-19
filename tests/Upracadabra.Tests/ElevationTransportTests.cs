using System.Buffers.Binary;
using System.Text;
using Upracadabra.Platform.Windows.AppUpdates.Elevation;
using Xunit;
namespace Upracadabra.Tests;
public sealed class ElevationTransportTests
{
 private static ElevationPeerFacts Parent=>new(11,100,"S-1-5-21-1",2,@"C:\Program Files\Upracadabra\Upracadabra.exe",false,true);
 private static ElevationPeerFacts Worker=>new(22,200,"S-1-5-21-1",2,@"C:\Program Files\Upracadabra\Upracadabra.exe",true,true);
 [Fact]public void SameUserApprovedWorkerAndOriginalParentAuthenticate(){ElevationPeerPolicy.RequireParent(Parent,11,100,Worker);ElevationPeerPolicy.RequireWorker(Worker,22,200,Parent);}
 [Fact]public void DifferentAdminAccountCannotTouchOriginalUsersPackage(){Assert.Throws<ElevationIdentityException>(()=>ElevationPeerPolicy.RequireParent(Parent,11,100,Worker with{UserSid="S-1-5-21-2"}));}
 [Theory][InlineData(23,200,2,true)][InlineData(22,201,2,true)][InlineData(22,200,3,true)][InlineData(22,200,2,false)]public void WrongPidCreationSessionOrPrivilegeIsRejected(int pid,long ticks,int session,bool elevated){Assert.Throws<ElevationIdentityException>(()=>ElevationPeerPolicy.RequireWorker(Worker with{ProcessId=pid,CreatedUtcTicks=ticks,SessionId=session,Elevated=elevated},22,200,Parent));}
 [Fact]public void DifferentOrWritableImageCannotBorrowUac(){Assert.Throws<ElevationIdentityException>(()=>ElevationPeerPolicy.RequireWorker(Worker with{ImagePath=@"C:\Temp\Other.exe"},22,200,Parent));Assert.Throws<ElevationIdentityException>(()=>ElevationPeerPolicy.RequireWorker(Worker with{ProtectedImage=false},22,200,Parent));}
 [Theory][InlineData(0)][InlineData(-1)][InlineData(4_194_305)]public async Task InvalidFrameLengthIsRejectedBeforePayloadAllocation(int length){var bytes=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(bytes,length);await using var channel=new ElevationWire(new MemoryStream(bytes));await Assert.ThrowsAsync<InvalidDataException>(()=>channel.ReadAsync(default));}
 [Theory][InlineData("{\"Kind\":\"shell\"}")][InlineData("{\"Kind\":\"cancel\",\"Kind\":\"apply\"}")][InlineData("{\"Kind\":\"cancel\",\"ExecutablePath\":\"evil.exe\"}")]public async Task UnknownDuplicateOrCommandPayloadIsRejected(string json){var data=Encoding.UTF8.GetBytes(json);var bytes=new byte[data.Length+4];BinaryPrimitives.WriteInt32LittleEndian(bytes,data.Length);data.CopyTo(bytes,4);await using var channel=new ElevationWire(new MemoryStream(bytes));await Assert.ThrowsAsync<InvalidDataException>(()=>channel.ReadAsync(default));}
 [Fact]public async Task FramedControlRoundTripsWithoutAnExecutionPath(){await using var stream=new MemoryStream();await using var wire=new ElevationWire(stream);await wire.SendAsync(new("cancel"));stream.Position=0;Assert.Equal("cancel",(await wire.ReadAsync(default))!.Kind);}
}
