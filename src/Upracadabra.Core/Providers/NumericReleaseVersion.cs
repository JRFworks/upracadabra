using Upracadabra.Core.Catalog;
using System.Text.RegularExpressions;
namespace Upracadabra.Core.Providers;
public static class NumericReleaseVersion
{
    // Product-specific dotted integer releases, not a generic SemVer coercion.
    public static VersionRelation Compare(string? candidate, string? installed, bool esr = false)
    {
        if (!TryParse(candidate, esr, out var left) || !TryParse(installed, esr, out var right)) return VersionRelation.Unknown;
        for (var i = 0; i < Math.Max(left.Length, right.Length); i++)
        {
            var comparison = (i < left.Length ? left[i] : 0).CompareTo(i < right.Length ? right[i] : 0);
            if (comparison != 0) return comparison > 0 ? VersionRelation.Greater : VersionRelation.Less;
        }
        return VersionRelation.Equal;
    }
    public static bool TryParse(string? text, bool esr, out int[] parts)
    {
        parts = [];
        if (text is null || text.Length > 64) return false;
        if (esr && text.EndsWith("esr", StringComparison.Ordinal)) text = text[..^3];
        if (!Regex.IsMatch(text, @"\A(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){1,3}\z", RegexOptions.CultureInvariant)) return false;
        var values = text.Split('.'); parts = new int[values.Length];
        for (var i = 0; i < values.Length; i++) if (!int.TryParse(values[i], out parts[i])) return false;
        return true;
    }
}
