using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Canterlot.Update;

// Only an actual extracted editor may update an outer portable app. Never enumerate
// Downloads, infer a path from a filename, or accept one from model/WebView input.
internal sealed class PortableLauncherPath(string root,Guid cacheId,string current)
{
    internal record Candidate(string Path,Guid Id,Version Version,string Digest);
    internal record Origin(string Path,string Version,Guid Build,string Digest);
    internal string Root=>root;
    internal Guid CacheId=>cacheId;
    internal static PortableLauncherPath Current(string version)
    {
        var root=Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var cache=Path.TrimEndingDirectorySeparator(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Canterlot Studio","Portable"));
        if(!OperatingSystem.IsWindows() ||
            !SameLocalPath(Path.GetDirectoryName(root),cache) ||
            !SameLocalPath(Environment.ProcessPath,Path.Combine(root,PackageTree.App)) ||
            !Guid.TryParseExact(Path.GetFileName(root),"N",out var id))
            throw new InvalidOperationException("Это окно открыто не из переносного выпуска Canterlot Studio. Откройте скачанный EXE с GitHub.");
        PackageTree.NoLinks(root);
        return new(root,id,version);
    }
    // NTFS TEMP/user profile paths occasionally have inherited 8.3 spellings.
    // Normalize only regular existing paths, not links, device or network aliases.
    static string ExpandShortPath(string path)
    {
        var buffer=new StringBuilder(32768);
        uint n=GetLongPathName(path,buffer,(uint)buffer.Capacity);
        if(n==0||n>=buffer.Capacity)throw new IOException("Не удалось определить точное имя файла.");
        return buffer.ToString();
    }
    static bool SameLocalPath(string? a,string b)
    {
        if(a==null)return false;
        try{
            PackageTree.NoLinks(a);PackageTree.NoLinks(b);
            return string.Equals(ExpandShortPath(a),ExpandShortPath(b),StringComparison.OrdinalIgnoreCase);
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException){return false;}
    }
    internal Origin? ReadOrigin()
    {
        try {
            var path=Path.Combine(root,LauncherRecord.Name);
            using var source=OpenLocal(path,false);
            if(source.Length is <=0 or >32768)return null;
            using var reader=new StreamReader(source,LauncherRecord.Utf8,false);
            var f=reader.ReadToEnd().Split('\n');
            if(f.Length!=5 || f[0]!=LauncherRecord.Format || f[1]!=current || !Guid.TryParseExact(f[2],"N",out var id) || id!=cacheId ||
               f[3].Length!=64 || !f[3].All(Uri.IsHexDigit) || !Path.IsPathFullyQualified(f[4]))return null;
            return new(f[4],f[1],id,f[3]);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException or System.Security.SecurityException){return null;}
    }
    internal Candidate Validate(string path,Origin? origin=null)
    {
        var c=Inspect(path);
        if(c.Version!=ReleaseFeed.Parse(current)||c.Id!=cacheId)
            throw new InvalidDataException("Выберите исходный переносной EXE именно версии "+current+" (та же сборка). Файл не изменён.");
        // Older versions have no record. Explicit native selection then establishes a
        // new fingerprint; when provenance exists, matching MVID alone is insufficient.
        if(origin!=null && !SameDigest(c.Digest,origin.Digest))
            throw new InvalidDataException("Контрольная сумма исходного EXE изменилась. Этот файл не будет заменён.");
        return c;
    }
    internal Candidate? TryValidate(string? path,Origin? origin=null)
    {
        if(string.IsNullOrWhiteSpace(path))return null;
        try{return Validate(path,origin);}catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or BadImageFormatException or ArgumentException or NotSupportedException or System.Security.SecurityException){return null;}
    }
    internal static bool SameDigest(string left,string right)=>CryptographicOperations.FixedTimeEquals(Convert.FromHexString(left),Convert.FromHexString(right));
    internal static Candidate Inspect(string path,bool exe=true)
    {
        using var stream=OpenLocal(path,exe);
        if(stream.Length is <=0 or >ReleaseFeed.MaxDownload)throw new InvalidDataException("Неожиданный размер исходного EXE.");
        using var pe=new PEReader(stream,PEStreamOptions.LeaveOpen);
        if(!pe.HasMetadata)throw new InvalidDataException("Файл не является переносной сборкой Canterlot Studio.");
        var meta=pe.GetMetadataReader();var info=FileVersionInfo.GetVersionInfo(path);
        var v=meta.IsAssembly?meta.GetAssemblyDefinition().Version:null;
        if(v==null || v.Revision!=0 || v.Build<0 || info.ProductName!="Canterlot Studio")
            throw new InvalidDataException("Файл не является переносной сборкой Canterlot Studio.");
        var id=meta.GetGuid(meta.GetModuleDefinition().Mvid);
        if(id==Guid.Empty)throw new InvalidDataException("Неизвестная сборка.");
        stream.Position=0;var digest=Convert.ToHexString(SHA256.HashData(stream));
        return new(Path.GetFullPath(path),id,new Version(v.Major,v.Minor,v.Build),digest);
    }
    internal static FileStream OpenLocal(string path,bool exe)
    {
        if(!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\",StringComparison.Ordinal) || path.IndexOf(':',2)>=0 ||
           (exe && !path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Автообновление поддерживает только обычный локальный EXE.");
        path=Path.GetFullPath(path);
        if(new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
            throw new InvalidDataException("Автообновление поддерживает только обычный локальный EXE.");
        PackageTree.NoLinks(path);
        path=ExpandShortPath(path);
        PackageTree.NoLinks(path);
        var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try{
            var final=new StringBuilder(32768);
            var size=GetFinalPathNameByHandle(stream.SafeFileHandle,final,(uint)final.Capacity,0);
            if(!GetFileInformationByHandle(stream.SafeFileHandle,out var info) || info.Nlinks!=1 ||
               (info.Attributes&(uint)(FileAttributes.Directory|FileAttributes.Device|FileAttributes.ReparsePoint))!=0 ||
               size==0 || size>=final.Capacity || !string.Equals(final.ToString(),@"\\?\"+path,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Не поддерживаются ссылки, перенаправленные пути и нестандартные файлы.");
            return stream;
        }catch{stream.Dispose();throw;}
    }
    [StructLayout(LayoutKind.Sequential)]struct FileInfoNative{public uint Attributes,CtimeLow,CtimeHigh,AtimeLow,AtimeHigh,MtimeLow,MtimeHigh,Volume,SizeHigh,SizeLow,Nlinks,IndexHigh,IndexLow;}
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GetFileInformationByHandle(SafeFileHandle h,out FileInfoNative info);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern uint GetLongPathName(string path,StringBuilder output,uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern uint GetFinalPathNameByHandle(SafeFileHandle h,StringBuilder name,uint size,uint flags);
}
