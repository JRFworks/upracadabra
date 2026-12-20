using System.Diagnostics;
using System.Text;

namespace Upracadabra.Platform.Windows.Store;

internal interface IStoreCliProcess : IDisposable
{
    bool Start(); void CloseInput(); bool HasExited { get; } int ExitCode { get; }
    TextReader Output { get; } TextReader Error { get; }
    Task WaitForExitAsync(); void Kill();
}
/// <summary>Owns only its read-only CLI process; no shell or Store mutation vocabulary.</summary>
public sealed class WindowsStoreCliRunner : IStoreCliRunner
{
    private readonly SemaphoreSlim slots;
    private readonly Func<ProcessStartInfo, IStoreCliProcess> create;
    private readonly TimeSpan scopedBudget;
    private readonly TimeSpan pendingBudget;
    private const int Limit = 65536;
    // One cold inventory-wide lookup can take over a minute. Keep it within
    // the scan deadline, leaving time for per-app checks without retrying the list.
    public WindowsStoreCliRunner(int maxConcurrent = 2) : this(start => new OwnedProcess(start), TimeSpan.FromSeconds(8), maxConcurrent)
        => pendingBudget = TimeSpan.FromSeconds(70);
    internal WindowsStoreCliRunner(Func<ProcessStartInfo, IStoreCliProcess> create, TimeSpan budget, int maxConcurrent = 2)
    {
        if (maxConcurrent is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(maxConcurrent));
        slots = new(maxConcurrent, maxConcurrent);
        this.create = create;
        scopedBudget = pendingBudget = budget;
    }
    public async Task<StoreCliResult> RunAsync(StoreCliRequest request, CancellationToken cancellationToken)
    {
        // Validate before starting any process, even when the caller is cancelled.
        var arguments = request.Arguments();
        var budget = request.Operation == StoreCliOperation.Pending ? pendingBudget : scopedBudget;
        // The owned deadline includes queue admission. A foreground timeout must
        // never leave a command waiting to start later when another slot opens.
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        admission.CancelAfter(budget);
        var work = RunOwnedAsync(arguments, budget, admission.Token);
        _ = work.ContinueWith(done => _ = done.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try { return await work.WaitAsync(budget + TimeSpan.FromSeconds(1), cancellationToken); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return new(-1, "", TimedOut: true); }
        catch (TimeoutException) { admission.Cancel(); return new(-1, "", TimedOut: true); }
        // WaitAsync's caller-cancellation callback can run before the linked
        // source's callback. Cancel before disposing that linkage in every exit.
        finally { admission.Cancel(); }
    }
    private async Task<StoreCliResult> RunOwnedAsync(IReadOnlyList<string> arguments, TimeSpan budget, CancellationToken cancellationToken)
    {
        await slots.WaitAsync(cancellationToken);
        try
        {
            var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "store.exe");
            var start = new ProcessStartInfo(alias) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = new UTF8Encoding(false, true), StandardErrorEncoding = new UTF8Encoding(false, true) };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = create(start);
            cancellationToken.ThrowIfCancellationRequested();
            if (!process.Start()) throw new IOException("Microsoft Store CLI did not start.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(budget);
            var exit = process.WaitForExitAsync();
            Task<string> output = Task.FromResult("");
            Task<string> error = Task.FromResult("");
            try
            {
                // Even --apply false prompts on a positive result in this version.
                // No ambient console input may approve it. Closure failure aborts
                // the check through the same owned-process drain as other failures.
                process.CloseInput();
                output = ReadBoundedAsync(process.Output, deadline.Token);
                error = ReadBoundedAsync(process.Error, deadline.Token);
                // A failed/oversized pipe ends the operation immediately, rather than
                // waiting for a writer blocked behind a full redirected pipe.
                var pending = new List<Task> { exit, output, error };
                while (pending.Count > 0)
                {
                    var done = await Task.WhenAny(pending).WaitAsync(deadline.Token);
                    await done; pending.Remove(done);
                }
                return new(process.ExitCode, await output, await error) { InputClosed = true };
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return new(-1, "", TimedOut: true); }
            catch (InvalidDataException) { return new(-1, "", Truncated: true); }
            catch (DecoderFallbackException) { return new(-1, "", "Microsoft Store output was not valid UTF-8."); }
            finally
            {
                deadline.Cancel();
                if (!process.HasExited) { try { process.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } }
                // Keep the slot and Process alive until the owned process actually exits,
                // even if a foreground caller has stopped waiting.
                try { await exit; } finally { await ObserveAsync(output); await ObserveAsync(error); }
            }
        }
        finally { slots.Release(); }
    }
    private static async Task<string> ReadBoundedAsync(TextReader reader, CancellationToken token)
    {
        var result = new StringBuilder(); var buffer = new char[2048]; int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) != 0)
        {
            if (result.Length + count > Limit) throw new InvalidDataException("Microsoft Store output exceeded its bound.");
            result.Append(buffer, 0, count);
        }
        return result.ToString();
    }
    private static async Task ObserveAsync(Task task) { try { await task; } catch { } }
    private sealed class OwnedProcess(ProcessStartInfo start) : IStoreCliProcess
    {
        private readonly Process process = new() { StartInfo = start };
        public bool Start() => process.Start();
        public void CloseInput() => process.StandardInput.Close();
        public bool HasExited => process.HasExited;
        public int ExitCode => process.ExitCode;
        public TextReader Output => process.StandardOutput;
        public TextReader Error => process.StandardError;
        public Task WaitForExitAsync() => process.WaitForExitAsync();
        public void Kill() => process.Kill(entireProcessTree: false);
        public void Dispose() => process.Dispose();
    }
}
