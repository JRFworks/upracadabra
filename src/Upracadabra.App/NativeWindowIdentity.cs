using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
namespace Upracadabra.App;
internal static class NativeWindowIdentity
{
    internal const string AppId = "JRF.Upracadabra";
    internal static int ProcessResult { get; private set; }
    internal static int WindowResult { get; private set; }
    internal static void SetProcess(bool preview) => ProcessResult = SetCurrentProcessExplicitAppUserModelID(preview ? AppId + ".Preview" : AppId);
    internal static void Attach(Window window, bool preview)
    {
        window.SourceInitialized += (_, _) => {
            var hwnd = new WindowInteropHelper(window).Handle; var iid = typeof(IPropertyStore).GUID;
            WindowResult = SHGetPropertyStoreForWindow(hwnd, ref iid, out var store);
            if (WindowResult == 0)
            {
                try
                {
                    var payload = System.Diagnostics.Process.GetCurrentProcess().MainModule!.FileName!;
                    foreach (var (id, value) in new[] { (5u, preview ? AppId + ".Preview" : AppId), (2u, $"\"{payload}\""), (3u, $"{payload},-32512"), (4u, "Upracadabra!") })
                    {
                        var key = new PropertyKey { Format = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = id };
                        var variant = new PropVariant { Type = 31, Pointer = Marshal.StringToCoTaskMemUni(value) };
                        try { Marshal.ThrowExceptionForHR(store.SetValue(ref key, ref variant)); }
                        finally { Marshal.FreeCoTaskMem(variant.Pointer); }
                    }
                    WindowResult = store.Commit();
                }
                catch (Exception error) { WindowResult = error.HResult; }
                finally { Marshal.ReleaseComObject(store); }
            }
            ApplyCaption(window);
        };
        System.ComponentModel.PropertyChangedEventHandler changed = (_, _) => window.Dispatcher.Invoke(() => ApplyCaption(window));
        SystemParameters.StaticPropertyChanged += changed;
        window.Closed += (_, _) => SystemParameters.StaticPropertyChanged -= changed;
    }
    internal static void ApplyCaption(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle; if (hwnd == IntPtr.Zero) return;
        var highContrast = ((App)Application.Current).IsHighContrast;
        uint dark = highContrast ? 0u : 1u, caption = highContrast ? 0xFFFFFFFF : 0x003B1B1A,
            border = highContrast ? 0xFFFFFFFF : 0x00573C37, text = highContrast ? 0xFFFFFFFF : 0x00FFF5F5;
        DwmSetWindowAttribute(hwnd,20,ref dark,4); DwmSetWindowAttribute(hwnd,34,ref border,4);
        DwmSetWindowAttribute(hwnd,35,ref caption,4); DwmSetWindowAttribute(hwnd,36,ref text,4);
    }
    internal static object Readback(Window window,bool preview)
    {
        var hwnd=new WindowInteropHelper(window).Handle;var iid=typeof(IPropertyStore).GUID;
        Marshal.ThrowExceptionForHR(SHGetPropertyStoreForWindow(hwnd,ref iid,out var store));
        var properties=new Dictionary<uint,string>();
        try {
            foreach(var id in new[]{2u,3u,4u,5u}){
                var key=new PropertyKey{Format=new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),Id=id};
                Marshal.ThrowExceptionForHR(store.GetValue(ref key,out var value));
                try{properties[id]=value.Type==31?Marshal.PtrToStringUni(value.Pointer)??"":"Unavailable";}finally{PropVariantClear(ref value);}
            }
        }finally{Marshal.ReleaseComObject(store);}
        var expected=preview?AppId+".Preview":AppId;
        if(properties[5]!=expected || !properties[3].EndsWith(",-32512",StringComparison.Ordinal))throw new InvalidOperationException("Native taskbar identity readback failed.");
        Marshal.ThrowExceptionForHR(GetCurrentProcessExplicitAppUserModelID(out var pointer));string processId;
        try{processId=Marshal.PtrToStringUni(pointer)??"";}finally{Marshal.FreeCoTaskMem(pointer);}
        if(processId!=expected)throw new InvalidOperationException("Native process identity readback failed.");
        var captionResult=DwmGetWindowAttribute(hwnd,35,out var caption,4);
        var style=GetWindowLongPtr(hwnd,-16).ToInt64();
        if((style & 0xB0000)!=0xB0000)throw new InvalidOperationException("Native minimize, maximize or system-menu controls are missing.");
        return new{ProcessAppUserModelId=processId,WindowAppUserModelId=properties[5],RelaunchCommand=properties[2],RelaunchIconResource=properties[3],DisplayName=properties[4],CaptionColor=caption,CaptionReadHResult=captionResult,NativeControlsPreserved=true,PhysicalTaskbarPinCacheVerified=false};
    }
    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Format; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size=24)] private struct PropVariant { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public IntPtr Pointer; }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index,out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key,out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key,ref PropVariant value);
        [PreserveSig] int Commit();
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] private static extern int SetCurrentProcessExplicitAppUserModelID(string id);
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd,uint attribute,ref uint value,int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd,uint attribute,out uint value,int size);
    [DllImport("shell32.dll")] private static extern int GetCurrentProcessExplicitAppUserModelID(out IntPtr pointer);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd,int index);
}
