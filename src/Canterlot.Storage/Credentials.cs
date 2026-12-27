using System.ComponentModel;
using System.Runtime.InteropServices;
namespace Canterlot.Storage;

public interface ICredentialVault
{
    string? Read(string target);
    void Write(string target,string value);
    void Delete(string target);
}

/// <summary>Uses the user's OS vault; there is deliberately no filesystem fallback.</summary>
public sealed class WindowsCredentialVault : ICredentialVault
{
    [StructLayout(LayoutKind.Sequential)] struct Entry
    {
        public uint Flags,Type; public IntPtr TargetName,Comment; public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint BlobSize; public IntPtr Blob; public uint Persist,AttributeCount; public IntPtr Attributes,Alias,UserName;
    }
    const int NotFound=1168;
    static void Check(){if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Windows Credential Manager required.");}
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool CredReadW(string name,uint type,uint flags,out IntPtr ptr);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool CredWriteW(ref Entry entry,uint flags);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool CredDeleteW(string target,uint type,uint flags);
    [DllImport("advapi32.dll",ExactSpelling=true)] static extern void CredFree(IntPtr p);

    static (bool Found,string? Value) One(string target)
    {
        if(!CredReadW(target,1,0,out var ptr)){int code=Marshal.GetLastWin32Error();if(code==NotFound)return(false,null);throw new Win32Exception(code);}
        try{
            var e=Marshal.PtrToStructure<Entry>(ptr);if(Marshal.PtrToStringUni(e.UserName)!="api")return(true,null);
            if(e.BlobSize>2560||e.BlobSize%2!=0||e.Blob==IntPtr.Zero)throw new InvalidDataException("Unexpected vault entry.");
            return(true,Marshal.PtrToStringUni(e.Blob,(int)e.BlobSize/2));
        }finally{CredFree(ptr);}
    }
    public string? Read(string target){Check();return One(target).Value??One("api@"+target).Value;}
    public void Write(string target,string value){
        Check();if(string.IsNullOrWhiteSpace(value)||value.Length>1280||value.Contains('\0'))throw new ArgumentException("Unsupported credential.");
        var previous=One(target);if(previous.Found&&previous.Value is null)throw new IOException("The credential slot belongs to a different account.");
        var e=new Entry{Type=1,Persist=2};
        try{
            e.TargetName=Marshal.StringToCoTaskMemUni(target);e.UserName=Marshal.StringToCoTaskMemUni("api");
            e.Blob=Marshal.StringToCoTaskMemUni(value);e.BlobSize=checked((uint)(value.Length*2));
            if(!CredWriteW(ref e,0))throw new Win32Exception(Marshal.GetLastWin32Error());
            // keyring could have created an older duplicate; do not allow it to reappear.
            DeleteOne("api@"+target);
        }finally{
            if(e.Blob!=IntPtr.Zero)Marshal.ZeroFreeCoTaskMemUnicode(e.Blob);
            Marshal.FreeCoTaskMem(e.UserName);Marshal.FreeCoTaskMem(e.TargetName);
        }
    }
    static void DeleteOne(string target){if(One(target).Value==null)return;if(!CredDeleteW(target,1,0)){var code=Marshal.GetLastWin32Error();if(code!=NotFound)throw new Win32Exception(code);}}
    public void Delete(string target){Check();DeleteOne("api@"+target);DeleteOne(target);}
}
