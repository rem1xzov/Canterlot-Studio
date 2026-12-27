using Canterlot.Studio;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

sealed class Fixture : IAsyncDisposable
{
    readonly WebApplication app;
    readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory("canterlot-team-smoke-");
    public string Workspace => scratch.FullName;
    public StudioHost Host {get;}
    public string Endpoint {get; private set;} = "";
    public string Model => "loopback-team-fixture";
    public Func<JsonElement,object> Reply { get; set; } = _ => Text("OK");
    public int Requests;
    public string? ExpectedFixtureToken;
    public Exception? ServerFault;
    int serial;
    public static object Text(string content) => new {role="assistant",content};
    public object Tool(string name,object args) => new { role="assistant", tool_calls=new[]{new {index=0,id="test_"+Interlocked.Increment(ref serial),type="function",function=new {name,arguments=JsonSerializer.Serialize(args)}}}};
    public static void Check(bool condition, string message){if(!condition)throw new IOException(message);}
    public static string Messages(JsonElement wire,string role) => string.Join("\n",wire.GetProperty("messages").EnumerateArray().Where(x=>x.GetProperty("role").GetString()==role).Select(x=>x.TryGetProperty("content",out var c)?c.ToString():""));
    public static HashSet<string> Tools(JsonElement wire) => !wire.TryGetProperty("tools",out var tools)||tools.ValueKind!=JsonValueKind.Array ? [] : tools.EnumerateArray().Select(x=>x.GetProperty("function").GetProperty("name").GetString()!).ToHashSet(StringComparer.Ordinal);

    public Fixture(string file)
    {
        file=Path.GetFullPath(file); if(!File.Exists(file))throw new FileNotFoundException("Missing published core.",file);
        bool dll=Path.GetExtension(file).Equals(".dll",StringComparison.OrdinalIgnoreCase);
        var dotnet=Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(),"..","..","..",OperatingSystem.IsWindows()?"dotnet.exe":"dotnet"));
        Host=new StudioHost(()=>{var p=new ProcessStartInfo(dll?dotnet:file){WorkingDirectory=Path.GetDirectoryName(file)!};if(dll)p.ArgumentList.Add(file);return p;});
        var b=WebApplication.CreateSlimBuilder();b.Logging.ClearProviders();b.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));app=b.Build();
        app.MapPost("/v1/chat/completions",async (HttpContext http)=>{
            try{
                using var d=await JsonDocument.ParseAsync(http.Request.Body,cancellationToken:http.RequestAborted);
                var w=d.RootElement;Check(w.GetProperty("model").GetString()==Model,"Unexpected model.");
                var auth=http.Request.Headers.Authorization.ToString();
                Check(ExpectedFixtureToken is null ? auth=="" : auth=="Bearer "+ExpectedFixtureToken, "Unexpected test Authorization header.");
                Interlocked.Increment(ref Requests);
                var delta=JsonSerializer.SerializeToElement(Reply(w));
                http.Response.ContentType="text/event-stream";var finish=delta.TryGetProperty("tool_calls",out _)?"tool_calls":"stop";
                await http.Response.WriteAsync("data: "+JsonSerializer.Serialize(new{choices=new[]{new{index=0,delta,finish_reason=finish}},usage=new{prompt_tokens=200,completion_tokens=20,total_tokens=220}})+"\n\ndata: [DONE]\n\n",http.RequestAborted);
            }catch(Exception e) when(!http.RequestAborted.IsCancellationRequested){ServerFault=e;http.Response.StatusCode=422;}
        });
    }
    public async Task Start(){await app.StartAsync();Endpoint=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()+"/v1";}
    public async ValueTask DisposeAsync(){await app.StopAsync();await app.DisposeAsync();scratch.Delete(true);}
}
