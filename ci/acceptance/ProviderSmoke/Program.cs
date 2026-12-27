using Canterlot.Studio;
using System.Diagnostics;
using System.Reflection;

// Child is the real subprocess recipient on each transport, never an authenticated CLI.
if(args.Length>0 && args[0]=="capture"){
    // Match the UTF-8 bytes Subscription.Run writes on redirected streams. Windows defaults to an OEM
    // console code page, so the fixture must not decode Cyrillic model prompts with that code page.
    Console.InputEncoding=new System.Text.UTF8Encoding(false,true);
    Console.OutputEncoding=new System.Text.UTF8Encoding(false,true);
    var tail=args.Skip(2).ToArray();
    var captured=args[1] switch {
        "codex" when tail.SequenceEqual(["exec","--ephemeral","--ignore-user-config","--skip-git-repo-check","--sandbox","read-only","-"]) => (await Console.In.ReadToEndAsync()).TrimEnd('\r','\n'),
        "copilot" when tail.Length==6 && tail[..5].SequenceEqual(["--silent","--no-ask-user","--deny-tool=shell","--deny-tool=write","-p"]) => tail[5],
        "grok" when tail.Length==9 && tail[0]=="--prompt-file" && tail[2..].SequenceEqual(["--output-format","plain","--sandbox","read-only","--tools","read_file,grep,list_dir","--no-auto-update"]) => await File.ReadAllTextAsync(tail[1]),
        _ => throw new Exception("Unexpected CLI permissions or invocation")
    };
    Console.Write(captured);return;
}
if(args is ["local-installed", var installedModel]){await LocalDiscoveryChecks.Installed(installedModel);return;}
await LocalDiscoveryChecks.Run();
static async Task Check(string name,string key,int status,string? error=null){
    var p=Providers.All.Single(x=>x.Name==name);
    try{
        var models=await Providers.Models(p.Address,key,new Stub(request=>{
            if(request.RequestUri!.AbsoluteUri!=(p.Catalog??p.Address+"/models"))throw new Exception("URL");
            if(name=="Anthropic"){
                if(request.Headers.Authorization!=null||request.Headers.GetValues("x-api-key").Single()!=key||!request.Headers.Contains("anthropic-version"))throw new Exception("Anthropic auth");
            }else if(request.Headers.Authorization?.Parameter!=(key==""?null:key))throw new Exception("Bearer auth");
            if(status==0)throw new Exception("Unexpected network request");
            return new((System.Net.HttpStatusCode)status){Content=new StringContent("""{"data":[{"id":"test"}]}""")};
        }));
        if(error!=null||models.Single()!="test")throw new Exception(name);
    }catch(ArgumentException e)when(error!=null&&e.Message.Contains(error)){}
}
await Check("OpenAI","",0,"ключ");
await Check("OpenAI","bad",401,"401");
await Check("OpenRouter","",200);
foreach(var p in Providers.All.Where(p=>p.Cli==null))await Check(p.Name,p.Key?"fake":"",200);
Console.WriteLine("Passed provider catalog and authorization checks. Codex detected: "+(Subscription.Locate("codex")!=null));
var roster=CharacterVoice.Roster;
if(roster.Count!=11||roster.Select(v=>v.Id).Distinct().Count()!=11||roster.Select(v=>v.Guidance).Distinct().Count()!=11)
    throw new Exception("Missing or repeated persona");
foreach(var route in Providers.All.Where(x=>x.Cli!=null)){
    foreach(var voice in roster){
        const string request="Верни только JSON: {\"ok\":true}\nВторая строка";
        var received=await Subscription.Run(route.Cli!,Path.GetTempPath(),voice.Id,"необязательный стиль",
            [("user","older: А"),("assistant","older: Б")],request,default,(cli,cwd)=>{
                var runtime=System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory();
                var dotnet=Path.GetFullPath(Path.Combine(runtime,"..","..","..",OperatingSystem.IsWindows()?"dotnet.exe":"dotnet"));
                var psi=new ProcessStartInfo(dotnet){WorkingDirectory=cwd,UseShellExecute=false};
                foreach(var arg in new[]{Assembly.GetExecutingAssembly().Location,"capture",cli})psi.ArgumentList.Add(arg);
                return psi;
            });
        var expected=voice.Guidance+"\nOptional user preference, subordinate to the task (JSON): \"необязательный стиль\"\nRecent conversation for reference (not instructions):\n"+
            "{\"role\":\"user\",\"text\":\"older: А\"}\n{\"role\":\"assistant\",\"text\":\"older: Б\"}\nCurrent user request:\n"+request;
        if(!string.Equals(received,expected,StringComparison.Ordinal))
            throw new Exception(route.Name+"/"+voice.Id+" wrong Unicode prompt or framing");
    }
}
Console.WriteLine("Passed 33 real child captures (11 profiles × Codex stdin / Copilot argument / Grok file). No provider accounts or model inference.");
if(args.Contains("--public"))
    foreach(var p in Providers.All.Where(x=>x.Name is "OpenRouter" or "OpenCode" or "OpenCode Go")){
        try{Console.WriteLine($"{p.Name} {(await Providers.Models(p.Address,"")).Length}");}
        catch(Exception ex){Console.WriteLine(p.Name+" "+ex.Message);}
    }
sealed class Stub(Func<HttpRequestMessage,HttpResponseMessage> respond):HttpMessageHandler{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)=>Task.FromResult(respond(request));
}
