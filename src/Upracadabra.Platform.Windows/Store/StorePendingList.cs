using System.Globalization;
using System.Text.RegularExpressions;
using Upracadabra.Core.Store;

namespace Upracadabra.Platform.Windows.Store;

internal sealed record PendingPackage(string Name, string Publisher, string InstalledVersion);

public static partial class StoreCliProtocol
{
    // Microsoft Store product 9P1J8S7CCWWT lists this exact package family in FulfillmentData.
    internal const string ClipchampId = "9P1J8S7CCWWT";
    internal static bool IsClipchamp(StoreInstalledIdentity identity) =>
        identity.Kind == StoreIdentityKind.MsixFamily && identity.DisplayName == "Microsoft Clipchamp"
        && identity.QueryIdentity.Equals("Clipchamp.Clipchamp_yxz26nhyzhsrt", StringComparison.OrdinalIgnoreCase)
        && identity.StorePublisher is "Microsoft Corp." or "Microsoft Corporation";

    internal static bool PendingSupported(StoreCliResult result)
    {
        if (!GoodTransport(result) || Lines(result.Output) is not { } lines) return false;
        var end = Array.IndexOf(lines, "Options for sort:");
        if (end < 1 || lines.Count(line => line.StartsWith("Usage:", StringComparison.Ordinal)) != 1) return false;
        var contract = Regex.Replace(string.Join(' ', lines[..end]), @"\s+", " ").Replace("[ --", "[--");
        return contract == "Description: Check for updates across all installed apps " +
            "Usage: store updates [--filter <value>] [--sort <option>] [--reverse <value>] [--apply <value>] " +
            "Options: --filter Filter apps by name or publisher. --sort Sort option for the results. " +
            "--reverse Reverse the sorting order. --apply If true, updates will be applied immediately if available. " +
            "--help Show this help message";
    }

    // Only positive list entries can supplement a scoped check. The Version column
    // identifies the installed package and must never be used as an update target.
    internal static PendingPackage[]? ParsePending(StoreCliResult result)
    {
        if (!GoodTransport(result) || !result.InputClosed || Lines(result.Output) is not { } lines) return null;
        if (lines.SequenceEqual(["Checking for updates…", "No updates found."])) return [];
        if (lines.Length is < 11 or > 522 || lines[0] != "Checking for updates…") return null;
        // A narrow console wraps the two text columns. Accept a continuation
        // only immediately below a record, with both version and date empty.
        // Validate all reconstructed fields, counts and signed identities as usual.
        var records = new List<string[]>();
        int physicalLines = 0;
        foreach (var line in lines[7..^3])
        {
            var cells = Cells(line);
            if (cells.Length != 4) return null;
            if (cells[2].Length == 0 && cells[3].Length == 0)
            {
                if (records.Count == 0 || ++physicalLines > 4 ||
                    (cells[0].Length == 0 && cells[1].Length == 0)) return null;
                for (int column = 0; column < 2; column++)
                    if (cells[column].Length != 0)
                        records[^1][column] += " " + cells[column];
                continue;
            }
            if (records.Count == 128 || cells.Any(string.IsNullOrWhiteSpace)) return null;
            records.Add(cells);
            physicalLines = 1;
        }
        int count = records.Count;
        // The CLI changes both lines for a one-row list. Keep the original
        // bulk wording for older clients and never accept a mixed response.
        bool single = count == 1 && lines[2] == "Store-managed update available"
            && lines[3] == "This Store app update can be installed immediately.";
        bool bulk = lines[2] == "Store-managed updates available for bulk installation"
            && lines[3] == "These Store app updates can be installed together in a single operation.";
        if (!Regex.IsMatch(lines[1], $@"\A─+ Updates available \({count} found\) ─+\z")
            || !(single || bulk)
            || !Regex.IsMatch(lines[4], @"\A┌─+(┬─+){3}┐\z")
            || !Cells(lines[5]).SequenceEqual(["Name", "Publisher", "Version", "Date"])
            || !Regex.IsMatch(lines[6], @"\A├─+(┼─+){3}┤\z")
            || !Regex.IsMatch(lines[^3], @"\A└─+(┴─+){3}┘\z")
            || lines[^2] != $"Would you like to install the {count} Store update(s) now? [y/n] (y):"
            || lines[^1] != "Failed to read input in non-interactive mode.") return null;
        var packages = new List<PendingPackage>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cells in records)
        {
            if (cells.Any(x => x.Length is 0 or > 512 || x.Any(char.IsControl)
                || x.Contains('…') || x.Contains("...") || x.Contains('\uFFFD'))
                || !names.Add(cells[0]) || !VersionIsExact(cells[2])
                || !DateOnly.TryParseExact(cells[3], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                return null;
            packages.Add(new(cells[0], cells[1], cells[2]));
        }
        return packages.ToArray();

        static bool VersionIsExact(string value) => System.Version.TryParse(value, out var version)
            && version.Revision >= 0 && version.ToString() == value;
        static string[] Cells(string line) => line.StartsWith('│') && line.EndsWith('│') && line.Length > 2
            ? line[1..^1].Split('│', StringSplitOptions.TrimEntries) : [];
    }
}
