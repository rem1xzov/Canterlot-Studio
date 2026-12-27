using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

const string Result = "CANTERLOT_LOOPBACK_OK";
const string Original = "canterlot-fixture-contents";
if (args.Length != 2 || args[0] is not ("wire" or "voices" or "serve")) throw new ArgumentException("wire|voices <host exe|dll> | serve <new endpoint file>");
var checkingVoices=args[0]=="voices";
var servingUi = args[0] == "serve";
var storage = Path.GetFullPath(args[1]);
if(servingUi && File.Exists(storage)) throw new IOException("Refusing to overwrite an existing endpoint file.");
var builder = WebApplication.CreateSlimBuilder(Array.Empty<string>());
builder.Logging.ClearProviders(); builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
await using var app = builder.Build();
var calls=0;
var cases = new (string Id,string Name,string Stage)[]{
    ("rainbow-dash","Rainbow Dash","implement"), ("twilight-sparkle","Twilight Sparkle","single"), ("rarity","Rarity","single"),
    ("fluttershy","Fluttershy","single"), ("pinkie-pie","Pinkie Pie","single"), ("applejack","Applejack","single"),
    ("sunset-shimmer","Sunset Shimmer","single"), ("starlight-glimmer","Starlight Glimmer","single"),
    ("princess-celestia","Princess Celestia","plan"), ("princess-luna","Princess Luna","review"), ("princess-cadance","Princess Cadance","single")
};
int currentCase=0;
app.MapPost("/v1/chat/completions", async (HttpContext http) => {
    using var input=await JsonDocument.ParseAsync(http.Request.Body); var root=input.RootElement;
    if(root.GetProperty("model").GetString()!="canterlot-fixture"){http.Response.StatusCode=400;return;}
    Interlocked.Increment(ref calls);
    if(checkingVoices){
        var testCase=cases[Volatile.Read(ref currentCase)];
        var system=string.Join("\n",root.GetProperty("messages").EnumerateArray().Where(x=>x.GetProperty("role").GetString()=="system").Select(x=>x.GetProperty("content").ToString()));
        const string prefix="Canterlot character voice (presentation only): ";
        // Match exactly one selected identity, the task remains a real user message, not rewritten to match the character's specialty.
        if(system.Split(prefix,StringSplitOptions.None).Length!=2 ||
           !system.Contains(prefix+testCase.Name+".",StringComparison.Ordinal) ||
           !root.GetProperty("messages").EnumerateArray().Any(x=>x.GetProperty("role").GetString()=="user"&&x.GetProperty("content").ToString().Contains("Read sample.txt and confirm."))||
           (testCase.Stage=="plan"&&!system.Contains("Read-only planning stage"))||
           (testCase.Stage=="review"&&!system.Contains("Read-only review stage"))) {
            http.Response.StatusCode=422;return;
        }
    }
    var toolTurns=root.GetProperty("messages").EnumerateArray().Where(x=>x.GetProperty("role").GetString()=="tool").ToArray();
    // In normal agent mode request one real read, then assert the adapter's result is fed into the next HTTP request.
    bool ask=toolTurns.Length==0;
    if(!ask && !toolTurns.Any(x=>x.GetProperty("content").ToString().Contains(Original,StringComparison.Ordinal))) {http.Response.StatusCode=422;return;}
    if(!ask&&!checkingVoices&&!servingUi && !toolTurns.Any(t=>t.GetProperty("content").ToString().Contains("Дубль в этом батче",StringComparison.Ordinal))) {http.Response.StatusCode=422;return;}
    http.Response.ContentType="text/event-stream";
    async Task Send(object delta,string? finish=null) {
        await http.Response.WriteAsync("data: "+JsonSerializer.Serialize(new{choices=new[]{new{index=0,delta,finish_reason=finish}}})+"\n\n");
        await http.Response.Body.FlushAsync();
    }
    if(ask){
        if(!root.TryGetProperty("tools",out var tools)||!tools.EnumerateArray().Any(t=>t.GetProperty("function").GetProperty("name").GetString()=="read")){
            http.Response.StatusCode=422;return;
        }
        var read=new {name="read",arguments="{\"file_path\":\"sample.txt\"}"};
        var batch=new[]{new{index=0,id="test_read",type="function",function=read},new{index=1,id="test_read_again",type="function",function=read}};
        // Both identical calls have distinct IDs. Only one should ever reach the local tool pipe.
        await Send(new {role="assistant",tool_calls=(!checkingVoices&&!servingUi)?batch:batch[..1]});
        await Send(new {}, "tool_calls");
    }else{
        await Send(new {role="assistant",content="CANTERLOT_"});
        await Send(new {content="LOOPBACK_OK"}); await Send(new {}, "stop");
    }
    await http.Response.WriteAsync("data: [DONE]\n\n");
});
await app.StartAsync();
var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()+"/v1";
if(servingUi){
    await File.WriteAllTextAsync(storage,address);
    await app.WaitForShutdownAsync(); return;
}
if(!File.Exists(storage))throw new FileNotFoundException("Missing published core. Supply its absolute path.",storage);
string cwd=Directory.CreateTempSubdirectory("canterlot-core-smoke-").FullName;
try{
    File.WriteAllText(Path.Combine(cwd,"sample.txt"),Original);
    for(int test=0;test<(checkingVoices?cases.Length:1);test++){
        Volatile.Write(ref currentCase,test);
        int priorCalls=calls;
        bool dll=Path.GetExtension(storage).Equals(".dll",StringComparison.OrdinalIgnoreCase);
        var psi=new ProcessStartInfo(dll?"dotnet":storage){WorkingDirectory=Path.GetDirectoryName(storage)!,UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,CreateNoWindow=true};
        if(dll)psi.ArgumentList.Add(storage);
        using var proc=Process.Start(psi)??throw new IOException("Host did not start.");
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct=cts.Token;
        async Task<JsonElement> Get(){var line=await proc.StandardOutput.ReadLineAsync(ct)??throw new IOException("Unexpected EOF");using var doc=JsonDocument.Parse(line);return doc.RootElement.Clone();}
        async Task Put(object obj){await proc.StandardInput.WriteLineAsync(JsonSerializer.Serialize(obj)); await proc.StandardInput.FlushAsync(ct);}
        try{
            var hello=await Get();
            if(hello.GetProperty("engine").GetString()!="ConexyAgentRunner"||hello.GetProperty("upstream").GetString()!="ad30a756dcbf4645275d90815432a26a42fbe92b")throw new IOException("Wrong upstream host.");
            await Put(new{type="start",protocol=1,workspace=cwd,personaId=checkingVoices?cases[test].Id:"",stage=checkingVoices?cases[test].Stage:"single",prompt="Read sample.txt and confirm.",model="canterlot-fixture",endpoint=address,mode=checkingVoices&&cases[test].Stage is ("plan" or "review")?"readonly":"code",tools=new[]{"file_read"}});
            int reads=0;
            while(true){
                var ev=await Get();var type=ev.GetProperty("type").GetString();
                if(type=="tool"){
                    if(reads++!=0 || ev.GetProperty("name").GetString()!="file_read")throw new IOException("Unexpected tool.");
                    await Put(new{type="tool_result",id=ev.GetProperty("id").GetString(),output=File.ReadAllText(Path.Combine(cwd,"sample.txt")),error=false});
                } else if(type=="done"){
                    if(ev.GetProperty("status").GetString()!="completed"||ev.GetProperty("text").GetString()!=Result||reads!=1||calls-priorCalls!=2)throw new IOException("Missing end-to-end loopback result.");
                    break;
                }else if(type=="error")throw new IOException("Host failed.");
            }
            await proc.WaitForExitAsync(ct); if(proc.ExitCode!=0)throw new IOException("Nonzero host exit.");
            Console.WriteLine($"Passed: real pinned Conexy host, loopback HTTP/SSE, read tool and final response; {(checkingVoices?cases[test].Id:"legacy protocol")}, no paid model.");
        }finally{if(!proc.HasExited)proc.Kill(true);}
    }
}finally{Directory.Delete(cwd,true);await app.StopAsync();}
