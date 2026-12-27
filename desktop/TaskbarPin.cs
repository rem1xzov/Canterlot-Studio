using System.Runtime.InteropServices;
using Canterlot.Update;

sealed partial class Studio
{
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try {
            var local=PortableLauncherPath.Current(typeof(Studio).Assembly.GetName().Version!.ToString(3));
            var origin=local.ReadOrigin();
            if(origin==null)return;
            var launcher=local.TryValidate(origin.Path,origin);
            if(launcher!=null)TaskbarPin.Configure(Handle,launcher.Path);
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or InvalidDataException or COMException or ArgumentException or System.Security.SecurityException) {
            System.Diagnostics.Trace.TraceWarning("Taskbar properties unavailable: "+ex.Message);
        }
    }
}

// Explorer pins the program hosting the window unless it has an explicit relaunch command.
// Set the identity last, before the window is shown, so the shell sees a complete command.
internal static class TaskbarPin
{
    [StructLayout(LayoutKind.Sequential)]
    struct Key { public Guid Format; public uint Id; }

    [StructLayout(LayoutKind.Explicit,Size=24)]
    struct Variant {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Text;
    }

    [ComImport,Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore {
        void GetCount(out uint count);
        void GetAt(uint index,out Key key);
        void GetValue(ref Key key,out Variant value);
        void SetValue(ref Key key,ref Variant value);
        void Commit();
    }

    [DllImport("shell32.dll",PreserveSig=false)]
    static extern void SHGetPropertyStoreForWindow(IntPtr hwnd,ref Guid iid,out IPropertyStore store);

    internal static void Configure(IntPtr hwnd,string launcher)
    {
        var iid=typeof(IPropertyStore).GUID;
        SHGetPropertyStoreForWindow(hwnd,ref iid,out var store);
        try {
            void Set(uint id,string text){
                var key=new Key{Format=new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),Id=id};
                var value=new Variant{Type=31,Text=Marshal.StringToCoTaskMemUni(text)};
                try {store.SetValue(ref key,ref value);}
                finally {Marshal.FreeCoTaskMem(value.Text);}
            }
            Set(2,"\""+launcher+"\"");
            Set(3,"\""+launcher+"\",0");
            Set(4,"Canterlot Studio");
            Set(5,"Canterlot.Studio.Portable");
        } finally {Marshal.ReleaseComObject(store);}
    }
}
