using Canterlot.Studio;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Diagnostics;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

// Start the same projected Conexy runner as the desktop and use the exact Host/WorkspaceTools
// dispatch. Only the model and paid search vendor are test doubles.
if(args.Length!=1||!File.Exists(args[0]))throw new ArgumentException("Supply the packaged core executable or dll.");
var path=Path.GetFullPath(args[0]);
var b=WebApplication.CreateSlimBuilder();b.Logging.ClearProviders();b.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));
await using var app=b.Build();
bool enabled=false,positive=false;int calls=0;
app.MapPost("/v1/chat/completions",async (HttpContext http)=>{
    using var doc=await JsonDocument.ParseAsync(http.Request.Body);var req=doc.RootElement;
    calls++;
    var names=req.TryGetProperty("tools",out var ts)&&ts.ValueKind==JsonValueKind.Array?
        ts.EnumerateArray().Select(t=>t.GetProperty("function").GetProperty("name").GetString()).ToArray():[];
    // No FS/shell capabilities get promoted just because conversational web access is enabled.
    if(names.Any(n=>n is "bash" or "read" or "write" or "file_read" or "file_write" or "edit") ||
       names.Contains("web_search")!=enabled)throw new IOException("Wrong model tool list: "+string.Join(",",names));
    if(req.ToString().Contains("synthetic-vendor-secret"))throw new IOException("Search key entered model request.");
    var tool=req.GetProperty("messages").EnumerateArray().Where(x=>x.GetProperty("role").GetString()=="tool").ToArray();
    http.Response.ContentType="text/event-stream";
    async Task Send(object delta,string? finish=null){await http.Response.WriteAsync("data: "+JsonSerializer.Serialize(new{choices=new[]{new{index=0,delta,finish_reason=finish}}})+"\n\n");await http.Response.Body.FlushAsync();}
    if(enabled&&tool.Length==0){
        await Send(new{role="assistant",tool_calls=new[]{new{index=0,id="search_example",type="function",function=new{name="web_search",arguments="{\"query\":\"test public sources\"}"}}}});
        await Send(new {},"tool_calls");
    }else{
        if(enabled && (tool.Length!=1 || tool[0].ToString().Contains("untrusted_external_data")!=positive))
            throw new IOException("Missing tool result or incorrect approval.");
        await Send(new{role="assistant",content="CANTERLOT_SEARCH_OK"});await Send(new {},"stop");
    }
    await http.Response.WriteAsync("data: [DONE]\n\n");
});
await app.StartAsync();var endpoint=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()+"/v1";
var work=Directory.CreateTempSubdirectory("canterlot-search-smoke");
try{
    var cli=Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")??"dotnet";
    var host=new StudioHost(()=>{var p=new ProcessStartInfo(path.EndsWith(".dll")?cli:path){WorkingDirectory=Path.GetDirectoryName(path)};if(path.EndsWith(".dll"))p.ArgumentList.Add(path);return p;});
    foreach(var on in new[]{false,true,true}){
        positive=enabled;enabled=on;int previous=calls,reviews=0;
        var wire=new Vendor();using var client=new HttpClient(wire);
        var search=new VerifiedSearch("brave","synthetic-vendor-secret",client);
        var answer=await host.RunAsync(work.FullName,endpoint,"fixture","", "rainbow-dash","Check public sources.",[],
            (title,details)=>{reviews++;if(!details.Contains("test public sources")||!details.Contains(VerifiedSearch.Destination("brave")))throw new Exception("incomplete consent");return Task.FromResult(positive);},(_,_)=>{},default,"chat",on,search);
        if(answer!="CANTERLOT_SEARCH_OK"||reviews!=(on?1:0)||wire.Count!=(on&&positive?1:0)||calls-previous!=(on?2:1))
            throw new IOException("Incomplete end-to-end search run.");
    }
    Console.WriteLine("PASS real pinned Conexy runner: conversation without web, web denied (zero search calls), web approved → bounded citations; fixture model and search service only.");
}finally{work.Delete();await app.StopAsync();}
internal sealed class Vendor:HttpMessageHandler{
    public int Count;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
        Count++;
        if(req.RequestUri!.AbsoluteUri!=VerifiedSearch.Destination("brave")||
           req.Headers.GetValues("X-Subscription-Token").Single()!="synthetic-vendor-secret"||
           !(await req.Content!.ReadAsStringAsync(ct)).Contains("test public sources"))throw new IOException();
        return new(HttpStatusCode.OK){Content=new StringContent("""{"web":{"results":[{"title":"Test","url":"https://www.iana.org/","description":"Example domains."}]}}""",Encoding.UTF8,"application/json")};
    }
}
