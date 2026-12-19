using System.Text.Json;
using Upracadabra.App;
using Xunit;
using Xunit.Abstractions;

namespace Upracadabra.Tests;

public sealed class BatchElevationDiagnosticTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Production_diagnostic_completes_all_inert_batch_contracts()
    {
        var directory = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Upracadabra-batch-diagnostic-" + Guid.NewGuid().ToString("N")));
        Assert.False(Directory.Exists(directory));
        var exitCode = await BatchElevationDiagnostic.RunAsync(directory);
        var receiptPath = Path.Combine(directory, "batch-elevation.json");
        Assert.True(File.Exists(receiptPath), $"Diagnostic returned {exitCode} without a receipt: {directory}");
        var receipt = await File.ReadAllTextAsync(receiptPath);
        output.WriteLine(receiptPath);
        output.WriteLine(receipt);
        Assert.True(exitCode == 0, receipt);
        using var document = JsonDocument.Parse(receipt);
        var root = document.RootElement;
        Assert.True(root.GetProperty("Passed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("Failure").ValueKind);
        string[] expected =
        [
            "PASS: Preparation requests no elevation or executor",
            "PASS: Both fixed synthetic targets return verified fixture outcomes",
            "PASS: Two needed updates share one lazy worker connection",
            "PASS: The worker exits and the pipe closes after the batch",
            "PASS: A later batch of one opens and closes fresh authority",
            "PASS: Declining approval starts no synthetic native operation",
            "PASS: Declining batch approval stops the remaining queue without uncertainty",
            "PASS: Cancellation retains monitoring of a noncancellable active operation",
            "PASS: Stopping a batch never starts the remaining approved item",
            "PASS: Canceled batch drains its active operation and closes its worker",
            "PASS: Cancellation before preparation never opens a worker",
            "PASS: A consumed confirmed identity cannot replay",
            "PASS: Different-account elevation is rejected before per-user mutation"
        ];
        Assert.Equal(expected, root.GetProperty("Checks").EnumerateArray().Select(check => check.GetString()).ToArray());
        foreach (var counter in new[] { "UacRequests", "RealNativeUpdates", "RealInventoryCalls" })
            Assert.Equal(0, root.GetProperty(counter).GetInt32());
        Assert.False(root.GetProperty("OwnerDataAccessed").GetBoolean());
        Assert.False(root.GetProperty("SeparateElevatedProcessTested").GetBoolean());
        // Retain this unique synthetic receipt; never traverse or clean an owner directory.
    }
}
