using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace Canterlot.Storage;

internal static class Disk
{
    internal static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    internal static string LocalPath(string path)
    {
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\",StringComparison.Ordinal)
           ||path.StartsWith("//",StringComparison.Ordinal)||path.IndexOf('\0')!=-1)throw new ArgumentException("Choose a local absolute path.");
        var full=Path.GetFullPath(path);
        if(OperatingSystem.IsWindows() && (full.AsSpan(2).Contains(':')||new DriveInfo(Path.GetPathRoot(full)!).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram)))
            throw new ArgumentException("A local disk is required.");
        for(string? p=full;p!=null;p=Path.GetDirectoryName(p))
        {
            try { if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked paths are not supported."); }
            catch(FileNotFoundException){} catch(DirectoryNotFoundException){}
        }
        return full;
    }
    internal static byte[] Read(string path,int cap)
    {
        using var f=new FileStream(LocalPath(path),FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        return Read(f,f.Length,cap);
    }
    internal static byte[] Read(Stream f,long length,int cap)
    {
        if(length<0||length>cap)throw new InvalidDataException("Local data exceeds the allowed size.");
        var data=new byte[(int)length]; f.ReadExactly(data);
        if(f.ReadByte()!=-1)throw new IOException("The file changed while reading or is too large.");
        return data;
    }
    internal static T Json<T>(string p,int cap) =>
        JsonSerializer.Deserialize<T>(Read(p,cap))??throw new InvalidDataException("Empty local data.");
    internal static void WriteJson<T>(string path,T value,int cap)=>
        Write(path,JsonSerializer.SerializeToUtf8Bytes(value),cap);
    internal static void Write(string path,byte[] content,int cap)
    {
        if(content.Length>cap)throw new InvalidDataException("Local data exceeds the allowed size.");
        LocalPath(path); var dir=Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var tmp=Path.Combine(dir,"."+Guid.NewGuid().ToString("N")+".tmp");
        try {
            using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { f.Write(content); f.Flush(true); }
            File.Move(tmp,path,true);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
}
