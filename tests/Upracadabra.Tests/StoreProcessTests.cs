using System.Collections.Concurrent;
using System.Diagnostics;
using Upracadabra.Platform.Windows.Store;
using Xunit;
namespace Upracadabra.Tests;
public sealed class StoreProcessTests
{
    private sealed class Process : IStoreCliProcess
    {
        public readonly TaskCompletionSource Exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IgnoreKill; public bool Killed; public bool Disposed; public string Text = "captured output";
        public bool Start() => true;
        public void CloseInput() { }
        public bool HasExited => Exit.Task.IsCompleted;
        public int ExitCode => 0;
        public TextReader Output => new StringReader(Text);
        public TextReader Error => new StringReader("");
        public Task WaitForExitAsync() => Exit.Task;
        public void Kill() { Killed = true; if (!IgnoreKill) Exit.TrySetResult(); }
        public void Dispose() => Disposed = true;
    }
    [Fact]
    public async Task ProcessBoundaryUsesFixedArgumentsUtf8AndNoShellOrWindow()
    {
        var process = new Process(); process.Exit.SetResult(); ProcessStartInfo? launch = null;
        var runner = new WindowsStoreCliRunner(start => { launch = start; return process; }, TimeSpan.FromSeconds(1));
        var result = await runner.RunAsync(new(StoreCliOperation.Query, StorePrecedenceTests.Family), default);
        Assert.Equal("captured output", result.Output); Assert.NotNull(launch);
        Assert.False(launch.UseShellExecute); Assert.True(launch.CreateNoWindow); Assert.Equal(ProcessWindowStyle.Hidden, launch.WindowStyle);
        Assert.Equal("utf-8", launch.StandardOutputEncoding!.WebName);
        Assert.Equal(new[] { "update", StorePrecedenceTests.Family, "--apply", "false" }, launch.ArgumentList);
        Assert.EndsWith(Path.Combine("Microsoft", "WindowsApps", "store.exe"), launch.FileName); Assert.True(process.Disposed);
    }
    [Fact]
    public async Task TimeoutKillsOnlyTheOwnedProcessAndReturnsNoCurrentClaim()
    {
        var process = new Process(); var runner = new WindowsStoreCliRunner(_ => process, TimeSpan.FromMilliseconds(30));
        var result = await runner.RunAsync(new(StoreCliOperation.Help), default);
        Assert.True(result.TimedOut); Assert.True(process.Killed); Assert.True(process.Disposed);
    }
    [Fact]
    public async Task OversizedOutputIsRejectedAndTheOwnedWriterIsStopped()
    {
        var process = new Process { Text = new string('x', 65537) }; var runner = new WindowsStoreCliRunner(_ => process, TimeSpan.FromSeconds(1));
        var result = await runner.RunAsync(new(StoreCliOperation.Help), default);
        Assert.True(result.Truncated); Assert.True(process.Killed); Assert.Empty(result.Output);
    }
    [Fact]
    public async Task CancellationKillsOwnedProcessWithoutWaitingForAnUnrelatedStoreWindow()
    {
        var process = new Process(); var runner = new WindowsStoreCliRunner(_ => process, TimeSpan.FromSeconds(1));
        using var cancellation = new CancellationTokenSource();
        var work = runner.RunAsync(new(StoreCliOperation.Help), cancellation.Token); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await work);
        await process.Exit.Task.WaitAsync(TimeSpan.FromSeconds(1)); Assert.True(process.Killed);
    }
    [Fact]
    public async Task ProductionConcurrencyStopsAtThreeReadOnlyProcesses()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WindowsStoreCliRunner(4));
        var processes = new ConcurrentQueue<Process>();
        var runner = new WindowsStoreCliRunner(_ =>
        {
            var process = new Process();
            processes.Enqueue(process);
            return process;
        }, TimeSpan.FromSeconds(3), maxConcurrent: 3);
        var work = Enumerable.Range(0, 4).Select(_ => runner.RunAsync(new(StoreCliOperation.Help), default)).ToArray();
        try
        {
            Assert.Equal(3, processes.Count);
            processes.First().Exit.SetResult();
            await work[0].WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(SpinWait.SpinUntil(() => processes.Count == 4, TimeSpan.FromSeconds(2)));
        }
        finally { foreach (var process in processes) process.Exit.TrySetResult(); }
        await Task.WhenAll(work);
    }
    [Fact]
    public async Task TimedOutProcessesRetainActualSlotsUntilTheyExit()
    {
        var processes = new ConcurrentQueue<Process>();
        var runner = new WindowsStoreCliRunner(_ => { var process = new Process { IgnoreKill = true }; processes.Enqueue(process); return process; }, TimeSpan.FromMilliseconds(20));
        var first = runner.RunAsync(new(StoreCliOperation.Help), default); var second = runner.RunAsync(new(StoreCliOperation.Help), default);
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(3));
        // Both actual processes are still alive. Cancel an admitted waiter
        // explicitly instead of racing a 10 ms timer against a 20 ms timeout.
        using var cancellation = new CancellationTokenSource();
        var queued = runner.RunAsync(new(StoreCliOperation.Help), cancellation.Token);
        Assert.False(queued.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        Assert.Equal(2, processes.Count); Assert.All(processes, process => { Assert.True(process.Killed); Assert.False(process.Disposed); process.Exit.TrySetResult(); });
    }
    [Fact]
    public async Task ExpiredSlotWaitCannotStartACommandAfterItsResultWasReturned()
    {
        var processes = new ConcurrentQueue<Process>();
        var runner = new WindowsStoreCliRunner(_ => { var process = new Process { IgnoreKill = true }; processes.Enqueue(process); return process; }, TimeSpan.FromMilliseconds(20));
        try
        {
            await Task.WhenAll(runner.RunAsync(new(StoreCliOperation.Help), default), runner.RunAsync(new(StoreCliOperation.Help), default));
            Assert.True((await runner.RunAsync(new(StoreCliOperation.Help), default)).TimedOut);
            Assert.Equal(2, processes.Count);
            foreach (var process in processes) process.Exit.TrySetResult();
            await Task.Delay(60);
            Assert.Equal(2, processes.Count);
        }
        finally { foreach (var process in processes) process.Exit.TrySetResult(); }
    }
}
