using System.IO.Compression;
using System.Text.Json;

namespace Canterlot.Update;

internal static class PackageTree
{
    internal const string Marker = "canterlot.install.json", App = "Canterlot.Studio.exe", Helper = "Canterlot.UpdateHelper.exe";
    // In the small framework-dependent install the apphost requires this exact companion set.
    // Older single-file helpers ship none of the helper-specific companions; the app's own
    // Canterlot.Update.dll may be present in either layout. Partial layouts fail closed.
    static readonly string[] HelperCompanions=["Canterlot.UpdateHelper.dll","Canterlot.UpdateHelper.deps.json","Canterlot.UpdateHelper.runtimeconfig.json"];
    static readonly string[] FrameworkHelper=[Helper,..HelperCompanions,"Canterlot.Update.dll"];
    internal static string[] HelperFiles(string root)
    {
        var files=HelperCompanions.Any(f=>File.Exists(Path.Combine(root,f))||Directory.Exists(Path.Combine(root,f))) ? FrameworkHelper : [Helper];
        foreach(var file in files)
        {
            var path=Path.Combine(root,file);
            if(!File.Exists(path) || Directory.Exists(path)) throw new InvalidDataException("Update helper package is incomplete. Download a clean Canterlot Studio package.");
            NoLinks(path);
        }
        return [..files];
    }

    internal static string StageHelper(string from,string target)
    {
        NoLinks(target);
        foreach(var file in HelperFiles(from)) File.Copy(Path.Combine(from,file),Path.Combine(target,file));
        return Path.Combine(target,Helper);
    }

    // Used only after a successful readiness handshake and after the helper exited. Decline
    // to remove any transaction containing backups or unexpected file names/directories.
    internal static bool CleanupHelper(string work,Func<UpdateJob,bool> matchesJob)
    {
        NoLinks(work);
        var jobPath=Path.Combine(work,"job.json");
        var files=HelperFiles(work).Append("job.json").ToArray();
        if(!Directory.GetFileSystemEntries(work).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(files))return false;
        NoLinks(jobPath);
        if(new FileInfo(jobPath).Length>4096) return false;
        var job=JsonSerializer.Deserialize<UpdateJob>(File.ReadAllBytes(jobPath));
        if(job is null || !matchesJob(job))return false;
        foreach(var f in files) File.Delete(Path.Combine(work,f));
        Directory.Delete(work,false); return true;
    }

    internal const int MaxEntries = 8192;
    const long MaxFile = 280L<<20, MaxTree=768L<<20;

    internal static string Relative(string name)
    {
        if (name.Length is 0 or >512 || name.Contains('\\')) throw new InvalidDataException("Invalid package path.");
        foreach (var part in name.Split('/'))
        {
            if (part.Length is 0 or >180 || part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.') ||
                part.Any(c=>c<32 || "<>:\"|?*".Contains(c))) throw new InvalidDataException("Invalid package path.");
            var stem=part.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (stem is "AUX" or "NUL" or "CON" or "PRN" or "CONIN$" or "CONOUT$" ||
                (stem.Length==4 && (stem.StartsWith("COM",StringComparison.Ordinal) || stem.StartsWith("LPT",StringComparison.Ordinal)) &&
                "0123456789¹²³".Contains(stem[3]))) throw new InvalidDataException("Reserved Windows name.");
        }
        return name;
    }

    internal static void NoLinks(string path)
    {
        for (string? p=Path.GetFullPath(path); p!=null; p=Path.GetDirectoryName(p))
            if ((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("Linked install paths are not supported.");
    }

    internal static async Task Extract(string archive, string target, CancellationToken ct)
    {
        Directory.CreateDirectory(target);
        NoLinks(target);
        if (Directory.EnumerateFileSystemEntries(target).Any()) throw new IOException("Staging directory is not empty.");
        using var zip=ZipFile.OpenRead(archive);
        if (zip.Entries.Count is 0 or >MaxEntries) throw new InvalidDataException("Invalid package entry count.");
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kinds=new Dictionary<string,(string path, bool dir)>(StringComparer.OrdinalIgnoreCase);
        long total=0;
        foreach (var e in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            bool dir=e.FullName.EndsWith('/');
            var rel=Relative(dir ? e.FullName[..^1] : e.FullName);
            var mode=(e.ExternalAttributes >> 16)&0xf000;
            if ((e.ExternalAttributes&(int)FileAttributes.ReparsePoint)!=0 || mode!=0&&mode!=(dir?0x4000:0x8000) ||
                !seen.Add(rel) || e.Length>MaxFile || (total+=e.Length)>MaxTree || (dir && e.Length!=0))
                throw new InvalidDataException("Unsupported, duplicate or oversized package entry.");
            string part=""; var segments=rel.Split('/');
            for(int i=0;i<segments.Length;i++)
            {
                part=part.Length==0? segments[i]:part+"/"+segments[i];
                var spec=(part, dir || i+1<segments.Length);
                if(kinds.TryGetValue(part,out var previous) && previous!=spec)
                    throw new InvalidDataException("Conflicting package paths.");
                kinds[part]=spec;
            }
            var dst=Path.Combine(target, rel);
            if(dir) { Directory.CreateDirectory(dst); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            await using var from=e.Open();
            await using var to=new FileStream(dst,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true);
            if(await ReleaseFeed.CopyLimited(from,to,e.Length,ct)!=e.Length) throw new InvalidDataException("Truncated package entry.");
        }
    }

    internal static string VersionOf(string root) => ReadMarker(root).Version;

    internal static void Validate(string root, string version)
    {
        NoLinks(root);
        var marker=ReadMarker(root);
        if(marker.Version!=version) throw new InvalidDataException("Install version mismatch.");
        var allowed=marker.Files;
        if(!allowed.Contains(App)||!allowed.Contains(Helper)) throw new InvalidDataException("Incomplete Canterlot package.");
        var dirs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in allowed)
        {
            int slash=f.LastIndexOf('/');
            while(slash>=0) { dirs.Add(f[..slash]); slash=f.LastIndexOf('/',slash-1); }
        }
        var actual=new HashSet<string>(StringComparer.OrdinalIgnoreCase); var walk=new Stack<string>(); walk.Push(root);
        while(walk.TryPop(out var folder))
        {
            foreach(var file in Directory.EnumerateFileSystemEntries(folder))
            {
                var rel=Path.GetRelativePath(root,file).Replace(Path.DirectorySeparatorChar,'/');
                var attr=File.GetAttributes(file);
                if((attr&FileAttributes.ReparsePoint)!=0) throw new InvalidDataException("Linked package entry.");
                if((attr&FileAttributes.Directory)!=0)
                {
                    if(!dirs.Contains(rel)) throw new InvalidDataException("Install directory also contains unowned folders; extract into a dedicated folder.");
                    walk.Push(file);
                }
                else if(rel!=Marker && (!allowed.Contains(rel)||!actual.Add(rel)))
                    throw new InvalidDataException("Install directory also contains unowned files; updates will not overwrite them.");
            }
        }
        if(!actual.SetEquals(allowed)) throw new InvalidDataException("Install tree does not match its inventory.");
        HelperFiles(root);
    }

    static (string Version,HashSet<string> Files) ReadMarker(string root)
    {
        var path=Path.Combine(root,Marker); NoLinks(path);
        if(new FileInfo(path).Length>1024*1024) throw new InvalidDataException("Oversized marker.");
        using var doc=JsonDocument.Parse(File.ReadAllBytes(path));
        var json=doc.RootElement;
        if(json.GetProperty("product").GetString()!="CanterlotStudio") throw new InvalidDataException("Not a Canterlot installation.");
        var version=json.GetProperty("version").GetString()??"";
        ReleaseFeed.Parse(version);
        var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var e in json.GetProperty("files").EnumerateArray())
        {
            var name=Relative(e.GetString()??"");
            if(name.Equals(Marker,StringComparison.OrdinalIgnoreCase) || files.Count>=MaxEntries || !files.Add(name))
                throw new InvalidDataException("Invalid file inventory.");
        }
        return (version,files);
    }
}
