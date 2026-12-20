using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using Upracadabra.Core.Updates;
namespace Upracadabra.App.Updates;
#if STORE_PACKAGE
internal static class OwnInstallerBackendFactory
{
 internal static ISelfUpdateBackend Create(SelfUpdatePolicy policy)
 {
  return new StoreManaged();
 }
 private sealed class StoreManaged : ISelfUpdateBackend
 {
  public Task<SelfUpdateOffer?> CheckAsync(CancellationToken token) => Task.FromResult<SelfUpdateOffer?>(null);
  public Task DownloadAndValidateAsync(SelfUpdateOffer offer, IProgress<int>? progress, CancellationToken token)
   => throw new NotSupportedException("Microsoft Store manages this installation.");
  public Task<InstallerHandoffResult> LaunchInstallerAsync(SelfUpdateOffer offer, CancellationToken token)
   => throw new NotSupportedException("Microsoft Store manages this installation.");
 }
}
#else
internal static class OwnInstallerBackendFactory
{
 internal static ISelfUpdateBackend Create(SelfUpdatePolicy policy)
 {
  var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(30)};
  var parent=Path.GetDirectoryName(App.LocalDataDirectory())!;
  return new GitHubInstallerUpdateBackend(policy,client,Path.Combine(parent,"updates"),new WindowsInstallerVerifier(),new WindowsInstallerLauncher());
 }
}
public sealed class WindowsInstallerVerifier:IInstallerFileVerifier
{
 public Task<InstallerSignatureState> VerifyAsync(string path,InstallerReleaseManifest release,CancellationToken ct)
 {
  ct.ThrowIfCancellationRequested();var info=FileVersionInfo.GetVersionInfo(path);
  if(info.ProductName?.Trim()!="Upracadabra!"||!Version.TryParse(info.ProductVersion?.Trim(),out var actual)||!Version.TryParse(release.Version,out var expected)||actual.Major!=expected.Major||actual.Minor!=expected.Minor||actual.Build!=expected.Build)
   throw new InvalidDataException("Installer product/version identity does not match the checked release.");
  var status=SignatureStatus(path);
  if(status==0)return Task.FromResult(InstallerSignatureState.TrustedSigned);
  if(status==unchecked((int)0x800B0100))return Task.FromResult(InstallerSignatureState.Unsigned);
  throw new InvalidDataException($"Installer signature is invalid or cannot be verified (0x{status:X8}); nothing was launched.");
 }
 internal static int SignatureStatus(string path)
 {
  var action=new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");var name=Marshal.StringToCoTaskMemUni(path);var pointer=IntPtr.Zero;
  var file=new TrustFile{Size=(uint)Marshal.SizeOf<TrustFile>(),Path=name};
  var data=new TrustData{Size=(uint)Marshal.SizeOf<TrustData>(),UiChoice=2,UnionChoice=1,StateAction=1,ProviderFlags=0x1000};
  try {pointer=Marshal.AllocHGlobal(Marshal.SizeOf<TrustFile>());Marshal.StructureToPtr(file,pointer,false);data.File=pointer;return WinVerifyTrust(new IntPtr(-1),ref action,ref data);}
  finally {data.StateAction=2;WinVerifyTrust(new IntPtr(-1),ref action,ref data);if(pointer!=IntPtr.Zero)Marshal.FreeHGlobal(pointer);Marshal.FreeCoTaskMem(name);}
 }
 [StructLayout(LayoutKind.Sequential)]private struct TrustFile{public uint Size;public IntPtr Path,Handle,Subject;}
 [StructLayout(LayoutKind.Sequential)]private struct TrustData{public uint Size;public IntPtr PolicyCallback,SipClient;public uint UiChoice,RevocationChecks,UnionChoice;public IntPtr File;public uint StateAction;public IntPtr StateData,Url;public uint ProviderFlags,UiContext;public IntPtr SignatureSettings;}
 [DllImport("wintrust.dll",ExactSpelling=true,PreserveSig=true)]private static extern int WinVerifyTrust(IntPtr hwnd,ref Guid action,ref TrustData data);
}

#endif
