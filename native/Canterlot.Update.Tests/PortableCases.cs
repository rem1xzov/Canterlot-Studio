using Canterlot.Update;
using System.Net;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

internal static class PortableCases
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLink(string link,string existing,IntPtr security);
    const string Name="Canterlot-Studio.exe";
    static string Link(string version)=>$"https://github.com/rem1xzov/Canterlot-Studio/releases/download/v{version}/{Name}";
    static string Meta(string ver,byte[] bytes,string? digest=null,string? url=null,bool pre=false) =>
        JsonSerializer.Serialize(new{tag_name="v"+ver,draft=false,prerelease=pre,assets=new[]{new{name=Name,browser_download_url=url??Link(ver),digest="sha256:"+(digest??Convert.ToHexString(SHA256.HashData(bytes))),size=bytes.Length}}});
    static HttpClient Client(string meta,string version,byte[] bytes)=>new(new Fake(r=>r.RequestUri!.ToString() switch{
        ReleaseFeed.Api=>new(HttpStatusCode.OK){Content=new StringContent(meta)},
        var url when url==Link(version)=>new(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)},
        _=>throw new Exception("Unapproved URL")}));
    static void Check(bool value,string label){if(!value)throw new Exception(label);Console.WriteLine("PASS "+label);}
    static async Task Reject(Func<Task> action,string label){
        try{await action();}catch(Exception e)when(e is InvalidDataException or IOException or UnauthorizedAccessException or BadImageFormatException){Console.WriteLine("PASS reject "+label);return;}
        throw new Exception("Accepted "+label);
    }
    static Guid Mvid(string path){using var s=File.OpenRead(path);using var pe=new PEReader(s);var r=pe.GetMetadataReader();return r.GetGuid(r.GetModuleDefinition().Mvid);}
    internal static async Task Feed(){
        byte[] bytes=[1,2,3];const string next="0.4.3";const string from="0.4.2";
        foreach(var x in new[]{(from,false,true),(next,false,false),("0.5.0",false,false),(from,true,false)}){
            using var h=Client(Meta(next,bytes,pre:x.Item2),next,bytes);
            Check((await new ReleaseFeed(h).Latest(x.Item1,default,true)!=null)==x.Item3,"portable stable/version filter "+x);
        }
        foreach(var m in new[]{Meta(next,bytes,digest:"00"),Meta(next,bytes,url:"https://github.com/other/example.exe")}) {
            using var h=Client(m,next,bytes);await Reject(()=>new ReleaseFeed(h).Latest(from,default,true),"portable release metadata");
        }
        using var c=Client(Meta(next,bytes,digest:new string('F',64)),next,bytes);var feed=new ReleaseFeed(c);
        var offer=(await feed.Latest(from,default,true))!;var dir=Directory.CreateTempSubdirectory();
        try{await Reject(()=>feed.Download(offer,Path.Combine(dir.FullName,"next.exe"),default),"wrong executable SHA-256");}finally{dir.Delete(true);}
    }
    // Windows script supplies a synthetic old launcher, real new release candidate and a
    // same-version negative fixture that reports failed startup. Only product bytes from
    // an in-process fixture feed are served; production has no URL or digest override.
    internal static async Task Windows(string[] args){
        if(!OperatingSystem.IsWindows()||args.Length!=3||Environment.GetEnvironmentVariable("CANTERLOT_DISPOSABLE_USER")!="1")throw new InvalidOperationException("Windows disposable fixture required.");
        var temp=Directory.CreateTempSubdirectory("canterlot-portable-update-");
        try{
            var old=File.ReadAllBytes(args[0]); string current=System.Reflection.AssemblyName.GetAssemblyName(args[0]).Version!.ToString(3);
            var real=File.ReadAllBytes(args[1]);string next=System.Reflection.AssemblyName.GetAssemblyName(args[1]).Version!.ToString(3);
            var bad=File.ReadAllBytes(args[2]);var id=Mvid(args[0]);
            string target=Path.Combine(temp.FullName,"Моя студия (2).exe"),marker=Path.Combine(temp.FullName,"my-work-and-chats.json");
            File.WriteAllText(marker,"keep");File.WriteAllBytes(target,old);
            var sourceCache=Path.Combine(temp.FullName,id.ToString("N"));
            Directory.CreateDirectory(sourceCache);
            var context=new PortableLauncherPath(sourceCache,id,current);
            Check(context.ReadOrigin()==null,"pre-fix cache without a marker can use explicit validated file selection");
            var validated=context.Validate(target);
            Check(validated.Path==target && validated.Id==id,"explicit selection requires same running build");
            LauncherRecord.Save(sourceCache,target,id,new Version(current));
            var recorded=context.ReadOrigin()??throw new InvalidDataException("missing valid durable path");
            Check(recorded.Path==target && context.TryValidate(recorded.Path,recorded)!=null,"same original EXE saved then recovered from real marker format");
            string copy=Path.Combine(temp.FullName,"renamed copy.exe");
            File.Copy(target,copy);
            Check(context.Validate(copy,recorded).Digest==validated.Digest,"moved original has same build and SHA-256");
            await File.AppendAllTextAsync(copy,"modified PE overlay");
            await Reject(()=>Task.Run(()=>context.Validate(copy,recorded)),"same MVID and version but tampered bytes");
            File.Delete(copy);
            await Reject(()=>Task.Run(()=>context.Validate(args[1],recorded)),"newer version cannot be overwritten by previous cached editor");
            await Reject(()=>Task.Run(()=>new PortableLauncherPath(sourceCache,Guid.NewGuid(),current).Validate(target)),"stale build from unrelated cache");
            string hardlink=Path.Combine(temp.FullName,"link.exe");
            Check(CreateHardLink(hardlink,target,IntPtr.Zero),"created disposable hard-link negative fixture");
            await Reject(()=>Task.Run(()=>context.Validate(hardlink)),"linked launcher cannot be selected");
            File.Delete(hardlink);
            await Reject(()=>Task.Run(()=>context.Validate(target+":alternate")),"alternate file stream cannot be selected");
            File.AppendAllText(Path.Combine(sourceCache,LauncherRecord.Name),"\ninvalid");
            Check(context.ReadOrigin()==null,"malformed marker cannot select or authorize a path");
            Directory.Delete(sourceCache,true);
            async Task Run(byte[] candidate,Guid origin,string? digest=null){
                using var http=Client(Meta(next,candidate,digest),next,candidate);var u=new PortableUpdater(http,target,current,origin);
                var offered=(await u.Check(default))!;await u.Install(offered,default,TimeSpan.FromSeconds(110));
            }
            await Reject(()=>Run(bad,Guid.NewGuid()),"stale source EXE identity");
            await Reject(()=>Run(real,id,new string('0',64)),"wrong package hash");
            using(var held=new FileStream(target,FileMode.Open,FileAccess.Read,FileShare.Read))
                await Reject(()=>Run(bad,id),"original EXE locked against replacement");
            await Reject(()=>Run(bad,id),"new launch fails readiness");
            Check(File.ReadAllBytes(target).SequenceEqual(old),"old executable restored byte-for-byte; original path unchanged");
            using var watcher=new FileSystemWatcher(temp.FullName,".canterlot-update-*");
            var siblings=new System.Collections.Concurrent.ConcurrentQueue<string>();
            watcher.Created+=(_,e)=>{if(e.Name!=null && (e.Name.EndsWith(".exe")||e.Name.EndsWith(".download")))siblings.Enqueue(e.Name);};
            watcher.EnableRaisingEvents=true;
            await Run(real,id);
            watcher.EnableRaisingEvents=false;
            Check(siblings.IsEmpty,"no temporary download or second EXE next to launcher during update");
            Check(File.ReadAllBytes(target).SequenceEqual(real),"verified exact release EXE activated at original renamed path; real WebView signaled ready");
            Check(File.ReadAllText(marker)=="keep" && temp.GetFiles().Length==2,"surrounding user data retained; no staging leftovers");
        }finally{temp.Delete(true);}
    }
}
