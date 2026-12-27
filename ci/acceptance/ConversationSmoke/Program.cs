using Canterlot.Studio;
using Canterlot.Storage;
using System.Net;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

// The same store.Input -> StudioHost.RunAsync -> pinned Conexy -> HTTP provider -> AppendTurn path as the desktop.
// The server is a deterministic loopback fixture, not a live subscription or LLM.
if(args.Length!=1||!File.Exists(args[0]))throw new ArgumentException("Pass the complete published core executable or dll.");
var hostFile=Path.GetFullPath(args[0]); string? dotnet=Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
if(string.IsNullOrEmpty(dotnet))dotnet=Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(),"..","..","..",OperatingSystem.IsWindows()?"dotnet.exe":"dotnet"));
var host=new StudioHost(()=>{bool dll=hostFile.EndsWith(".dll",StringComparison.OrdinalIgnoreCase);var info=new ProcessStartInfo(dll?dotnet:hostFile){WorkingDirectory=Path.GetDirectoryName(hostFile)!};if(dll)info.ArgumentList.Add(hostFile);return info;});
var b=WebApplication.CreateSlimBuilder();b.Logging.ClearProviders();b.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));
await using var app=b.Build();
const string marker="violet-castle-671",first="Привет. Запомни для этого чата: "+marker,second="Что я попросил запомнить?",answer="Привет! Запомнила.";
int expected=0,seen=0;
app.MapPost("/v1/chat/completions",async (HttpContext http)=>{
    using var doc=await JsonDocument.ParseAsync(http.Request.Body);var wire=doc.RootElement;
    var messages=wire.GetProperty("messages").EnumerateArray().Where(x=>x.GetProperty("role").GetString()!="system")
        .Select(x=>(Role:x.GetProperty("role").GetString(),Text:x.GetProperty("content").ToString())).ToArray();
    // Assert complete consecutive user/assistant turns *on the provider wire*, not just in storage.
    bool hasHistory=messages.Any(x=>x.Role=="user"&&x.Text==first)&&messages.Any(x=>x.Role=="assistant"&&x.Text==answer);
    bool includes=messages.Any(x=>x.Text.Contains(marker,StringComparison.Ordinal));
    if((wire.TryGetProperty("tools",out var tools)&&tools.ValueKind==JsonValueKind.Array&&tools.GetArrayLength()!=0)||
       expected switch {0=>messages.Length!=1||messages[^1].Text!=first,1=>!hasHistory||messages[^1].Text!=second,2=>includes,3=>!includes,_=>true}){
        http.Response.StatusCode=422;return;
    }
    Interlocked.Increment(ref seen);
    http.Response.ContentType="text/event-stream";var response=expected==0?answer:"fixture-ok";
    await http.Response.WriteAsync("data: "+JsonSerializer.Serialize(new{choices=new[]{new{index=0,delta=new{role="assistant",content=response},finish_reason="stop"}}})+"\n\ndata: [DONE]\n\n");
    await http.Response.Body.FlushAsync();
});
await app.StartAsync();var endpoint=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()+"/v1";
var scratch=Directory.CreateTempSubdirectory("canterlot-conversation-smoke-");
try{
    var store=new StudioStore(scratch.FullName,new EmptyVault());var p=store.Profiles[0] with{Endpoint=endpoint,Model="loopback"};store.UpdateProfile(p);store.MarkConfigured(p);
    var root=store.ChatWorkspace;
    async Task Turn(string session,string prompt,bool approve=false){
        var prior=store.Recall(root,p,session,prompt,false);var input=store.Input(root,p,session,prompt,approve?prior:[]);
        var answer=await host.RunAsync(root,p.Endpoint,p.Model,null,p.Id,input.Text,input.History.Select(x=>(x.Role,x.Text)).ToArray(),(_,_)=>throw new Exception("Unexpected project operation"),(_,_)=>{},CancellationToken.None,"chat");
        if(answer!=(expected==0?"Привет! Запомнила.":"fixture-ok"))throw new Exception("No final fixture answer");
        store.AppendTurn(root,p,session,prompt,answer);expected++;
    }
    await Turn("default",first);store=new StudioStore(scratch.FullName,new EmptyVault());p=store.Profiles[0];await Turn("default",second);
    string sid=Guid.NewGuid().ToString("N");store.SaveSession(root,p,new(sid,"Другой чат"));
    await Turn(sid,"Привет");
    store.ConfigureMemory(root,p,true,true,"");await Turn(sid,"Как в прошлом чате",true);
    if(seen!=4)throw new IOException("Wrong number of provider requests");
    Console.WriteLine("PASS: 4 real Conexy/HTTP exchanges. Chat without project tools, turn 2 after reopen, fresh chat isolation, reviewed previous-chat recall.");
}finally{await app.StopAsync();scratch.Delete(true);}
sealed class EmptyVault:ICredentialVault{public string? Read(string t)=>null;public void Write(string t,string v)=>throw new NotSupportedException();public void Delete(string t)=>throw new NotSupportedException();}
