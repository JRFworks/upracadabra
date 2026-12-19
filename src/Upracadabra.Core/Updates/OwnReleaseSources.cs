using System.IO;
namespace Upracadabra.Core.Updates;
public static class OwnReleaseSources
{
    public const string PublicRepository="https://github.com/JRFworks/upracadabra";
    public static bool IsPublicRepository(string source)=>string.Equals(source,PublicRepository,StringComparison.Ordinal);
    public static bool SameApprovedSource(string candidate,string configured)
    {
        if(IsPublicRepository(configured))return IsPublicRepository(candidate);
        return Path.IsPathFullyQualified(candidate) && Path.IsPathFullyQualified(configured)
            && !candidate.StartsWith(@"\\",StringComparison.Ordinal) && !configured.StartsWith(@"\\",StringComparison.Ordinal)
            && string.Equals(Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar),Path.GetFullPath(configured).TrimEnd(Path.DirectorySeparatorChar),StringComparison.OrdinalIgnoreCase);
    }
}
