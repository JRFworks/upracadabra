using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
namespace Upracadabra.Platform.Windows.AppUpdates;
internal static class MozillaAuthenticode
{
    internal static bool Verify(string path) => VerifyPublisher(path, "Mozilla Corporation");
    internal static bool VerifyPublisher(string path, string publisher)
    {
        var file = new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>(), Path = Marshal.StringToHGlobalUni(path) };
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<TrustFile>());
        try
        {
            Marshal.StructureToPtr(file,pointer,false);
            var data = new TrustData { Size=(uint)Marshal.SizeOf<TrustData>(), UiChoice=2, UnionChoice=1, File=pointer, ProviderFlags=0x1000 };
            var action=new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            if(WinVerifyTrust(IntPtr.Zero,ref action,ref data)!=0)return false;
#pragma warning disable SYSLIB0057
            using var cert=new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return cert.GetNameInfo(X509NameType.SimpleName,false)==publisher
                && cert.SubjectName.Name?.Split(',').Any(x=>x.Trim()=="O="+publisher)==true;
        }
        finally{Marshal.FreeHGlobal(pointer);Marshal.FreeHGlobal(file.Path);}
    }
    [StructLayout(LayoutKind.Sequential)]private struct TrustFile{public uint Size;public IntPtr Path,Handle,KnownSubject;}
    [StructLayout(LayoutKind.Sequential)]private struct TrustData{public uint Size;public IntPtr PolicyCallback,SipClient;public uint UiChoice,RevocationChecks,UnionChoice;public IntPtr File;public uint StateAction;public IntPtr StateData,Url;public uint ProviderFlags,UiContext;public IntPtr SignatureSettings;}
    [DllImport("wintrust.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern int WinVerifyTrust(IntPtr window,ref Guid action,ref TrustData data);
}
