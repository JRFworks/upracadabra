namespace Upracadabra.Core.AppUpdates;

/// <summary>The package is selected when compiling, never by a command-line or settings switch.</summary>
public static class UpdateDistribution
{
#if STORE_PACKAGE
    public static bool IsStore => true;
#else
    public static bool IsStore => false;
#endif
}
