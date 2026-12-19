using System.IO;
namespace Upracadabra.Core.Updates;
public sealed record SelfUpdateOffer(Guid Token, string PackageId, string Version, string Channel, string Architecture, string FeedDirectory)
{ public string ReleaseNotes { get; init; } = ""; }
public sealed record SelfUpdatePolicy(string PackageId, string Channel, string Architecture, string CurrentVersion, string FeedDirectory)
{
    public void Validate(SelfUpdateOffer offer)
    {
        if (offer.PackageId != PackageId || offer.Channel != Channel || offer.Architecture != Architecture ||
            !System.Text.RegularExpressions.Regex.IsMatch(offer.Version, @"^\d+\.\d+\.\d+$") ||
            !Version.TryParse(offer.Version, out var next) || !Version.TryParse(CurrentVersion, out var current) || next <= current ||
            !OwnReleaseSources.SameApprovedSource(offer.FeedDirectory,FeedDirectory))
            throw new InvalidDataException("The release does not match this app, stable channel, architecture, version or approved release source.");
    }
}
