using System.IO;
namespace Upracadabra.App;
// Runs before WPF/startup composition. Invalid known modes must never select startup.
internal static class InspectionCommandDispatcher
{
    internal static int Run(string[] args, Action<string> firefox, Action<string,string> legacy, Func<int> startup)
    {
        // Retired UI acceptance route: never fall through into owner-state startup.
        if(args.Length>0&&args[0]=="--owner-outcome-test")return 42;
        if(args.Length==0||args[0] is not ("--inspect-legacy-fingerprint" or "--inspect-firefox-vendor-admission"))return startup();
        var isLegacy=args[0]=="--inspect-legacy-fingerprint";
        if(args.Length!=(isLegacy?3:2))return 42;
        var paths=new string[args.Length-1];
        for(var i=1;i<args.Length;i++)
        {
            if(!TryPath(args[i],out paths[i-1]))return 42;
        }
        if(isLegacy)legacy(paths[0],paths[1]);else firefox(paths[0]);
        return 0;
    }
    private static bool TryPath(string value,out string path)
    {
        path="";
        try
        {
            if(string.IsNullOrWhiteSpace(value)||!Path.IsPathFullyQualified(value)||value.IndexOfAny(Path.GetInvalidPathChars())>=0)return false;
            var full=Path.GetFullPath(value);var root=Path.GetPathRoot(full)!;
            if(full[root.Length..].Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)
                .Any(part=>part.IndexOfAny(Path.GetInvalidFileNameChars())>=0))return false;
            path=full;return true;
        }
        catch(Exception error) when(error is ArgumentException or NotSupportedException or PathTooLongException){return false;}
    }
}
