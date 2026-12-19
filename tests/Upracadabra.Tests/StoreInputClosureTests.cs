using System.Diagnostics;
using Upracadabra.Platform.Windows.Store;
using Xunit;
namespace Upracadabra.Tests;
public sealed class StoreInputClosureTests
{
    private sealed class Process : IStoreCliProcess
    {
        public readonly TaskCompletionSource Exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Closed; public bool ReadBeforeClose; public bool Killed; public bool FailClose; public bool Disposed;
        public bool Start() => true;
        public void CloseInput() { if (FailClose) throw new IOException("Input closure failed."); Closed = true; }
        public bool HasExited => Exit.Task.IsCompleted;
        public int ExitCode => 0;
        public TextReader Output { get { ReadBeforeClose |= !Closed; Exit.TrySetResult(); return new StringReader("capture"); } }
        public TextReader Error => new StringReader("");
        public Task WaitForExitAsync() => Exit.Task;
        public void Kill() { Killed = true; Exit.TrySetResult(); }
        public void Dispose() => Disposed = true;
    }
    [Fact]
    public async Task OwnedProcessInputIsRedirectedAndClosedBeforeReadingAnyResponse()
    {
        var process = new Process(); ProcessStartInfo? launch = null;
        var runner = new WindowsStoreCliRunner(start => { launch = start; return process; }, TimeSpan.FromSeconds(1));
        var result = await runner.RunAsync(new(StoreCliOperation.Query, StorePrecedenceTests.Family), default);
        Assert.True(launch!.RedirectStandardInput);
        Assert.True(process.Closed); Assert.False(process.ReadBeforeClose);
        var serialized = System.Text.Json.JsonSerializer.SerializeToNode(result)!.AsObject();
        Assert.True(serialized["InputClosed"]?.GetValue<bool>() ?? false);
        Assert.False(process.Killed);
    }
    [Fact]
    public async Task FailedInputClosureDrainsTheOwnedProcessWithoutReturningAnOpinion()
    {
        var process = new Process { FailClose = true };
        var runner = new WindowsStoreCliRunner(_ => process, TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<IOException>(() => runner.RunAsync(new(StoreCliOperation.Query, StorePrecedenceTests.Family), default));
        Assert.True(process.Killed); Assert.True(process.Disposed); Assert.False(process.ReadBeforeClose);
    }
}
