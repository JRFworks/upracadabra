using Microsoft.Management.Deployment;
using Upracadabra.Core.Store;

namespace Upracadabra.Platform.Windows.Store;

// Only fixed stage labels, SDK enums and numeric codes may enter saved diagnostics.
internal sealed class DesktopCatalogException(DesktopCatalogIssue issue, string reason) : Exception(reason)
{
    public DesktopCatalogIssue Issue { get; } = issue;

    internal static void CheckTerms(int agreementCount)
    {
        if (agreementCount > 0)
            throw new DesktopCatalogException(DesktopCatalogIssue.TermsRequired,
                "Microsoft Store requires source terms for desktop matching. Upracadabra has no approval to accept them. No catalog search ran.");
    }

    internal static void CheckConnection(ConnectResultStatus status, int? code)
    {
        if (status != ConnectResultStatus.Ok)
            throw Classify(DesktopCatalogIssue.Connection, code, status.ToString(),
                status == ConnectResultStatus.SourceAgreementsNotAccepted);
    }

    internal static void CheckSearch(FindPackagesResultStatus status, int? code, bool truncated)
    {
        if (status != FindPackagesResultStatus.Ok)
            throw Classify(DesktopCatalogIssue.Search, code, status.ToString());
        if (truncated)
            throw new DesktopCatalogException(DesktopCatalogIssue.Truncated,
                "Microsoft Store desktop search reached its result limit. Partial matches were discarded.");
    }

    internal static DesktopCatalogException Failure(DesktopCatalogIssue stage, int code) => Classify(stage, code);

    private static DesktopCatalogException Classify(DesktopCatalogIssue stage, int? code,
        string? status = null, bool termsRequired = false)
    {
        var kind = termsRequired || code == unchecked((int)0x8A150046) ? DesktopCatalogIssue.TermsRequired
            : code == unchecked((int)0x80070005) ? DesktopCatalogIssue.AccessDenied : stage;
        var detail = status is null ? "" : $" ({status})";
        var error = code is null ? "" : $" [0x{code:X8}]";
        return new(kind, $"Microsoft Store desktop catalog failed during {stage}{detail}{error}.");
    }
}
