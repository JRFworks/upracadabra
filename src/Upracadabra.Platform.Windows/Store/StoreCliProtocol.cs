using Upracadabra.Core.Store;

namespace Upracadabra.Platform.Windows.Store;

public enum StoreCliOperation { Help, ScopedHelp, Query, PendingHelp, Pending }
public sealed record StoreCliRequest(StoreCliOperation Operation, string? Identity = null)
{
    public IReadOnlyList<string> Arguments() => StoreCliProtocol.Arguments(this);
}
public sealed record StoreCliResult(int ExitCode, string Output, string Error = "", bool TimedOut = false, bool Truncated = false)
{
    public bool InputClosed { get; init; }
}
public sealed record StoreCliOpinion(StoreCheckOutcome Outcome, string Reason);
public interface IStoreCliRunner
{ Task<StoreCliResult> RunAsync(StoreCliRequest request, CancellationToken cancellationToken); }

public static partial class StoreCliProtocol
{
    public static bool IsSupported(StoreCliResult root, StoreCliResult scoped)
    {
        if (!GoodTransport(root) || !GoodTransport(scoped)) return false;
        var rootLines = Lines(root.Output); var scopedLines = Lines(scoped.Output);
        return rootLines is not null && scopedLines is not null
            && StorePreferencePolicy.IsCompatibleVersion(Version(root))
            && rootLines.Contains("Usage: store <command> [options]")
            && scopedLines.Where(x => x.StartsWith("Usage:", StringComparison.Ordinal))
                .SequenceEqual(["Usage: store update <update-id> [--apply <value>]"])
            && HasReadOnlyOption(scopedLines);
    }
    private static bool HasReadOnlyOption(string[] lines)
    {
        // Ignore column widths and line wrapping, but reject any change to the
        // meaning of --apply, duplicate options or a different command syntax.
        var start = Array.IndexOf(lines, "Options:");
        var end = Array.IndexOf(lines, "Examples:");
        if (start < 0 || end <= start || lines.Count(x => x == "Options:") != 1) return false;
        var options = string.Join(' ', lines[(start + 1)..end])
            .Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', options) ==
            "--apply If true, the update is applied immediately if available. --help Show this help message";
    }
    public static string? Version(StoreCliResult result)
    {
        if (!GoodTransport(result)) return null;
        var lines = Lines(result.Output);
        if (lines is null) return null;
        var versions = lines.Select(x => System.Text.RegularExpressions.Regex.Match(x, @"\Av([0-9]{1,8}\.[0-9]{1,8}\.[0-9]{1,8}\.[0-9]{1,8}) - Preview\z"))
            .Where(x => x.Success).Select(x => x.Groups[1].Value).ToArray();
        return versions.Length == 1 ? versions[0] : null;
    }
    public static StoreCliOpinion ParseScoped(string identity, string expectedName, StoreCliResult result)
        => ParseScoped(identity, expectedName, result, verifiedDesktop: false);

    internal static StoreCliOpinion ParseScoped(string identity, string expectedName, StoreCliResult result, bool verifiedDesktop,
        bool verifiedClipchamp = false)
    {
        if (!GoodTransport(result)) return new(StoreCheckOutcome.Failed, result.TimedOut
            ? "Microsoft Store checking timed out." : result.Truncated ? "Microsoft Store returned too much output." : "Microsoft Store could not complete the update check.");
        if ((!StorePreferencePolicy.IsFamily(identity) && !StorePreferencePolicy.IsProductId(identity))
            || string.IsNullOrWhiteSpace(expectedName) || expectedName.Length > 512 || expectedName.Any(char.IsControl))
            return new(StoreCheckOutcome.Unknown, "The exact Store query identity or product name is unresolved.");
        var lines = Lines(result.Output);
        if (lines is null) return Unknown();
        if (lines.Any(x => x.StartsWith("Error:", StringComparison.Ordinal)))
            return lines.Contains("Error: Could not find installed product metadata.")
                ? new(StoreCheckOutcome.Unknown, "Microsoft Store could not find installed metadata for this identity.")
                : new(StoreCheckOutcome.Failed, "Microsoft Store could not complete the update check.");
        if (lines.Length is 2 or 3 && lines[0] == "Checking updates…"
            && lines[^1] == $"✅ '{expectedName}' is already up to date"
            && (lines.Length == 2 || lines[1] == $"Checking updates for {expectedName}…"))
            return new(StoreCheckOutcome.Current, "Exact scoped Microsoft Store query explicitly reports this installation current.");
        // Desktop offers use the same exact prompt only after a verified catalog match.
        // The Preview CLI still prompts when --apply false finds an offer.
        if (result.InputClosed && (StorePreferencePolicy.IsFamily(identity)
            || verifiedDesktop && StorePreferencePolicy.IsProductId(identity)
            || verifiedClipchamp && identity == ClipchampId && expectedName == "Microsoft Clipchamp"
            || identity == PowerToysStore.Sku && expectedName == PowerToysStore.StoreName) && lines.SequenceEqual(new[] {
            "Checking updates\u2026", $"Checking updates for {expectedName}\u2026", $"\U0001F504 Update available for '{expectedName}'",
            "Would you like to apply the update? [y/n] (y):", "Failed to read input in non-interactive mode." }))
            return new(StoreCheckOutcome.UpdateAvailable, "Exact scoped Microsoft Store query reports an update; no target version was supplied and no approval input was sent.");
        // A global empty result and all other unobserved grammar are not per-app proof.
        return Unknown();
    }
    public static IReadOnlyList<string> Arguments(StoreCliRequest request)
    {
        if (request.Operation == StoreCliOperation.Help && request.Identity is null) return Array.AsReadOnly(new[] { "--help" });
        if (request.Operation == StoreCliOperation.ScopedHelp && request.Identity is null) return Array.AsReadOnly(new[] { "update", "--help" });
        if (request.Operation == StoreCliOperation.PendingHelp && request.Identity is null) return Array.AsReadOnly(new[] { "updates", "--help" });
        if (request.Operation == StoreCliOperation.Pending && request.Identity is null) return Array.AsReadOnly(new[] { "updates", "--apply", "false" });
        if (request.Operation == StoreCliOperation.Query && (StorePreferencePolicy.IsFamily(request.Identity) || StorePreferencePolicy.IsProductId(request.Identity)))
            return Array.AsReadOnly(new[] { "update", request.Identity!, "--apply", "false" });
        throw new ArgumentException("Only recognised read-only Store commands and exact identities are permitted.", nameof(request));
    }
    private static bool GoodTransport(StoreCliResult result) => result.ExitCode == 0 && !result.TimedOut && !result.Truncated
        && result.Output is { Length: <= 65536 } && string.IsNullOrWhiteSpace(result.Error);
    private static StoreCliOpinion Unknown() => new(StoreCheckOutcome.Unknown, "Microsoft Store did not return a recognised per-app update result.");
    private static string[]? Lines(string text)
    {
        text = System.Text.RegularExpressions.Regex.Replace(text, "\u001b\\[[0-9;]*m", "");
        if (text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))) return null;
        return text.TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
    }
}
