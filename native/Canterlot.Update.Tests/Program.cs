using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Canterlot.Update;

internal sealed class Fake(Func<HttpRequestMessage,HttpResponseMessage> act):HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)=>Task.FromResult(act(req));
}
internal static class Program
{
    static int passes;
    static readonly byte[] Bytes=Encoding.UTF8.GetBytes("offline fixture, not an exe");
    const string ZipUrl="https://github.com/rem1xzov/Canterlot-Studio/releases/download/v2.0.0/Canterlot-Studio-2.0.0-win-x64.zip";
    static string Meta(bool draft=false,bool pre=false,string? url=null,string? hash=null,int count=1)=>
        JsonSerializer.Serialize(new{tag_name="v2.0.0",draft,prerelease=pre,assets=Enumerable.Range(0,count).Select(x=>new{name="Canterlot-Studio-2.0.0-win-x64.zip",browser_download_url=url??ZipUrl,digest=hash??"sha256:"+Convert.ToHexString(SHA256.HashData(Bytes)),size=Bytes.Length})});
    static HttpResponseMessage Body(string json)=>new(HttpStatusCode.OK){Content=new StringContent(json)};
    static void Check(bool condition,string context)
    {
        if(!condition) throw new Exception(context);
        Console.WriteLine("PASS "+context); passes++;
    }
    static async Task Reject(Func<Task> run,string context)
    {
        try{await run();} catch(Exception e) when(e is IOException or InvalidDataException)
        { Check(true,context); return; }
        throw new Exception(context+" was not rejected");
    }
    static void Tree(string dir,string version)
    {
        Directory.CreateDirectory(dir);
        foreach(var file in new[]{PackageTree.App,PackageTree.Helper}) File.WriteAllText(Path.Combine(dir,file),version);
        File.WriteAllText(Path.Combine(dir,PackageTree.Marker),JsonSerializer.Serialize(new{product="CanterlotStudio",version,files=new[]{PackageTree.App,PackageTree.Helper}}));
    }
    static async Task Main(string[] args)
    {
        if(args.Length>0){await PortableCases.Windows(args);return;}
        await PortableCases.Feed();
        string temp=Directory.CreateTempSubdirectory("canterlot-test-").FullName;
        try
        {
            foreach(var m in new[]{Meta(),Meta(draft:true),Meta(pre:true)})
            {
                using var http=new HttpClient(new Fake(r=>{if(r.RequestUri!.ToString()!=ReleaseFeed.Api||r.Headers.Authorization!=null) throw new Exception("URL/auth"); return Body(m);}));
                Check((await new ReleaseFeed(http).Latest("1.11.0",default)!=null)==(m==Meta()),"Only published newer stable offers");
            }
            using(var h=new HttpClient(new Fake(r=>Body(Meta()))))
            {
                Check(await new ReleaseFeed(h).Latest("2.0.0",default)==null,"Already current");
                Check(await new ReleaseFeed(h).Latest("2.2.0",default)==null,"Never downgrade");
            }
            foreach(var m in new[]{Meta(url:"https://github.com/someone/other"),Meta(hash:"sha256:abc"),Meta(count:2)})
            {
                using var h=new HttpClient(new Fake(r=>Body(m)));
                await Reject(async()=>{await new ReleaseFeed(h).Latest("1.0.0",default);},"Reject invalid release asset");
            }
            foreach(string kind in new[]{"good","bad-redir","truncated","bad-hash"})
            {
                using var h=new HttpClient(new Fake(r=>
                {
                    if(r.RequestUri!.ToString()==ReleaseFeed.Api) return Body(Meta(hash:kind=="bad-hash"?"sha256:"+new string('F',64):null));
                    if(r.RequestUri.ToString()==ZipUrl)
                    {
                        var redirect=new HttpResponseMessage(HttpStatusCode.Redirect);
                        redirect.Headers.Location=new Uri(kind=="bad-redir"?"https://example.org/untrusted":"https://release-assets.githubusercontent.com/fixture"); return redirect;
                    }
                    return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(kind=="truncated"?Bytes[..^1]:Bytes)};
                }));
                var feed=new ReleaseFeed(h);var offer=(await feed.Latest("1.0.0",default))!;
                var file=Path.Combine(temp,kind);
                if(kind!="good") await Reject(()=>feed.Download(offer,file,default),"Reject "+kind);
                else {await feed.Download(offer,file,default);Check(File.ReadAllBytes(file).SequenceEqual(Bytes),"Bounded download GitHub redirect and SHA-256");}
            }
            foreach(var (name,mode) in new[]{("../x",0),("Bad\\file",0),("NUL.txt",0),("a:b",0),("link",0xa000),("test",0)})
            {
                var id=Guid.NewGuid().ToString("N");var zip=Path.Combine(temp,id+".zip");
                using(var z=ZipFile.Open(zip,ZipArchiveMode.Create))
                {
                    var e=z.CreateEntry(name);
                    if(mode!=0)e.ExternalAttributes=mode<<16;
                    if(name=="test")z.CreateEntry("TEST");
                }
                await Reject(()=>PackageTree.Extract(zip,Path.Combine(temp,id),default),"Reject archive "+name);
            }
            {
                var source=Path.Combine(temp,"zip-source");Tree(source,"1.0.0");
                var archive=Path.Combine(temp,"positive.zip");ZipFile.CreateFromDirectory(source,archive);
                var extracted=Path.Combine(temp,"good-stage");await PackageTree.Extract(archive,extracted,default);
                PackageTree.Validate(extracted,"1.0.0");Check(true,"Full clean package extracted and inventory matched");
                await Reject(()=>Task.Run(()=>PackageTree.Validate(extracted,"2.0.0")),"Inner version mismatch");
                File.Delete(Path.Combine(extracted,PackageTree.App));
                await Reject(()=>Task.Run(()=>PackageTree.Validate(extracted,"1.0.0")),"Missing inventoried file");
            }
            foreach(var framework in new[]{false,true})
            {
                var root=Path.Combine(temp,framework?"fdd-live":"bundle-live");
                Tree(root,"1.0.0");
                var companions=new[]{"Canterlot.UpdateHelper.dll","Canterlot.UpdateHelper.deps.json","Canterlot.UpdateHelper.runtimeconfig.json","Canterlot.Update.dll"};
                // The old single-file helper still works even if the UI uses its own Update.dll.
                foreach(var f in framework?companions:["Canterlot.Update.dll"])File.WriteAllText(Path.Combine(root,f),f);
                var work=Directory.CreateDirectory(Path.Combine(temp,framework?"fdd-work":"bundle-work")).FullName;
                string exe=PackageTree.StageHelper(root,work);
                Check(File.Exists(exe)&&Directory.GetFiles(work).Length==(framework?5:1),"Stage "+(framework?"framework helper companion set":"legacy single-file helper"));
                var job=new UpdateJob("Studio App","1.0.0","2.0.0",7,42);
                File.WriteAllBytes(Path.Combine(work,"job.json"),JsonSerializer.SerializeToUtf8Bytes(job));
                string neighbor=Path.Combine(work,"foreign.txt"); File.WriteAllText(neighbor,"keep");
                Check(!PackageTree.CleanupHelper(work,_=>true)&&File.Exists(neighbor),"Refuse cleanup with foreign file"); File.Delete(neighbor);
                Check(!PackageTree.CleanupHelper(work,_=>false)&&File.Exists(exe),"Refuse cleanup with wrong job");
                Check(PackageTree.CleanupHelper(work,j=>j==job)&&!Directory.Exists(work),"Exact staged helper cleanup");
                Check(File.Exists(Path.Combine(root,PackageTree.Helper)),"Live helper preserved");
                if(framework)
                {
                    File.Delete(Path.Combine(root,companions[1]));Directory.CreateDirectory(work);
                    await Reject(()=>Task.Run(()=>PackageTree.StageHelper(root,work)),"Incomplete framework helper rejected");
                    Check(Directory.GetFiles(work).Length==0,"Partial helper set was not copied");
                }
            }
            foreach(var success in new[]{true,false})
            {
                var parent=Directory.CreateDirectory(Path.Combine(temp,Guid.NewGuid().ToString("N"))).FullName;
                var live=Path.Combine(parent,"Canterlot");var work=Path.Combine(parent,"transaction");var stage=Path.Combine(work,"new");
                Tree(live,"1.0.0");Tree(stage,"2.0.0");
                var data=Path.Combine(parent,"profile.json"); File.WriteAllText(data,"preserve");
                var activated=false;var restarted=false;
                Task Change()=>InstallTransaction.Swap(live,work,"1.0.0","2.0.0",r=>
                {
                    Check(PackageTree.VersionOf(r)=="2.0.0","New tree active");
                    activated=true;return success?Task.CompletedTask:Task.FromException(new IOException("readiness failure"));
                },r=>{restarted=true;return Task.CompletedTask;});
                if(success) await Change(); else await Reject(Change,"Activation failure is reported after rollback");
                Check(activated && restarted==!success && PackageTree.VersionOf(live)==(success?"2.0.0":"1.0.0") && File.ReadAllText(data)=="preserve","Swap / rollback and config preservation");
                File.WriteAllText(Path.Combine(live,"user-project.txt"),"untouched");
                await Reject(()=>Task.Run(()=>PackageTree.Validate(live,PackageTree.VersionOf(live))),"Refuse mixed user/install folder");
            }
            Console.WriteLine($"{passes} checks passed, offline HTTP + filesystem fixtures.");
        }
        finally {Directory.Delete(temp,true);}
    }
}
