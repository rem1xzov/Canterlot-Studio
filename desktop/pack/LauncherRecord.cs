using System;
using System.IO;
using System.Text;
using System.Security.Cryptography;

// Shared format between the inbox .NET Framework launcher and the .NET editor.
// This is provenance for a *specific* extracted payload, never an update instruction.
internal static class LauncherRecord
{
    internal const string Name="launcher.path", Format="canterlot-launcher-v1";
    internal static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
    internal static void Save(string cacheEntry,string name,Guid build,Version version)
    {
        if(!Path.IsPathRooted(name))return;
        name=Path.GetFullPath(name);
        var drive=Path.GetPathRoot(name);
        if(name.StartsWith(@"\\",StringComparison.Ordinal) || name.IndexOf(':',2)>=0 || String.IsNullOrEmpty(drive) ||
           new DriveInfo(drive).DriveType==DriveType.Network)return;
        // Refuse redirected cache entries or launcher ancestors. The per-user local
        // cache inherits its Windows ACL; nothing here is an authorization token.
        CleanPath(cacheEntry);CleanPath(name);
        string record=Path.Combine(cacheEntry,Name);
        string temp=Path.Combine(cacheEntry,".launcher-"+Guid.NewGuid().ToString("N")+".tmp");
        string digest;
        using(var stream=new FileStream(name,FileMode.Open,FileAccess.Read,FileShare.Read))
        using(var sha=SHA256.Create())digest=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
        try {
            using(var target=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var writer=new StreamWriter(target,Utf8)) writer.Write(string.Join("\n",new[]{Format,version.ToString(3),build.ToString("N"),digest,name}));
            CleanPath(cacheEntry);CleanPath(temp);
            if(File.Exists(record)){CleanPath(record);File.Replace(temp,record,null);}
            else File.Move(temp,record);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    static void CleanPath(string path)
    {
        var p=Path.GetFullPath(path);
        while(true){
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked launcher or cache.");
            var parent=Path.GetDirectoryName(p);if(parent==null)break;p=parent;
        }
    }
}
