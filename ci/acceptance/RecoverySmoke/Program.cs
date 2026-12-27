using Canterlot.Studio;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

// Exercise the actual desktop adapter, pinned worker subprocess, disk tool, and approved shell.
// A loopback SSE fixture withholds the final report. It never uses credentials or a paid model.
if (args.Length != 1 || !File.Exists(args[0])) throw new ArgumentException("Supply the packaged core executable or DLL.");
var binary = Path.GetFullPath(args[0]);
string dotnet = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(),"..","..","..",OperatingSystem.IsWindows()?"dotnet.exe":"dotnet"));
var host = new StudioHost(() => {
    bool dll = binary.EndsWith(".dll",StringComparison.OrdinalIgnoreCase);
    var ps = new ProcessStartInfo(dll?dotnet:binary){WorkingDirectory=Path.GetDirectoryName(binary)!};
    if (dll) ps.ArgumentList.Add(binary);
    return ps;
});
var builder = WebApplication.CreateSlimBuilder(); builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback,0));
await using var server = builder.Build();
Func<JsonElement,object?> reply = _ => throw new InvalidOperationException("No active test");
server.MapPost("/v1/chat/completions", async (HttpContext http) => {
    using var body = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken:http.RequestAborted);
    if (http.Request.Headers.ContainsKey("Authorization")) throw new IOException("Unexpected credential in local test.");
    var message = reply(body.RootElement);
    if (message == null) { http.Response.StatusCode=400; await http.Response.WriteAsync("Scripted reporting failure",http.RequestAborted); return; }
    var delta = JsonSerializer.SerializeToElement(message);
    string finish = delta.TryGetProperty("tool_calls",out _)?"tool_calls":"stop";
    http.Response.ContentType="text/event-stream";
    await http.Response.WriteAsync("data: "+JsonSerializer.Serialize(new{choices=new[]{new{index=0,delta,finish_reason=finish}},usage=new{prompt_tokens=200,completion_tokens=20,total_tokens=220}})+"\n\ndata: [DONE]\n\n",http.RequestAborted);
});
await server.StartAsync();
var endpoint = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()+"/v1";
string[] cases = ["verified","arbitrary","failing","empty","denied","stale","external","pending","skipped","stopped","empty-report-green","empty-report-red","valid-report"];
var failures = new List<string>();
foreach(var kind in cases){
    var scratch = Directory.CreateTempSubdirectory("canterlot-evidence-");
    try{ await Run(kind,scratch.FullName); }
    catch(Exception e){ failures.Add(kind+": "+e.Message);Console.Error.WriteLine("FAIL "+failures[^1]); }
    finally{ scratch.Delete(true); }
}
await server.StopAsync();
if(failures.Count>0)throw new IOException(string.Join("\n",failures));

async Task Run(string kind,string dir){
    // Both the success and the failure test read the file actually written by the model fixture.
    const string file="normalize.cjs", code="exports.normalize = value => String(value).trim();\n";
    const string test="const {test}=require('node:test');const assert=require('node:assert/strict');"+
            "test('normalizes padded text',()=>assert.equal(require('./normalize.cjs').normalize(' x '),'EXPECTED'));";
    if(kind!="empty") File.WriteAllText(Path.Combine(dir,"normalize.test.cjs"),test.Replace("EXPECTED",kind is "failing" or "empty-report-red"?"does-not-match":"x"));
    string command = kind=="arbitrary" ? "echo NORMALIZE-NOT-A-TEST":"node --test";
    int calls=0, failedReports=0, saves=0, tested=0, toolErrors=0, reviewedCommand=0, completed=0, partial=0;
    bool stopped=false;string final="";
    using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(60));
    using var manual=CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
    var operations = new Queue<(string tool,object args)>();
    if(kind is "pending" or "skipped")
        operations.Enqueue(("todo_write",new{todos=new[]{new{id="extra",content="Document the public contract",status=kind,skip_reason=kind=="skipped"?"Not yet available":null}}}));
    operations.Enqueue(("write",new {file_path=file,content=code}));
    operations.Enqueue(("bash",new {command}));
    if(kind=="stale")operations.Enqueue(("write",new{file_path="uncertified.txt",content="post-test edit"}));
    reply = wire => {
        int n=Interlocked.Increment(ref calls);
        if(n>24)throw new IOException("The model fixture exceeded the expected bounded number of requests.");
        // Only the main coding request gets tools; auxiliary summarization receives no made-up evidence.
        if(n==2 && kind is ("pending" or "skipped") && !wire.GetRawText().Contains("Todo list updated",StringComparison.Ordinal))throw new IOException("Fixture did not observe a real outstanding checklist entry.");
        if(operations.TryDequeue(out var op)){
            return new{role="assistant",tool_calls=new[]{new{index=0,id="op_"+n,type="function",function=new{name=op.tool,arguments=JsonSerializer.Serialize(op.args)}}}};
        }
        Interlocked.Increment(ref failedReports);
        if(kind.StartsWith("empty-report-",StringComparison.Ordinal))return new{role="assistant",content=""};
        if(kind=="valid-report")return new{role="assistant",content="NORM-REPORT: Implementation and tests complete."};
        return null;
    };
    try{
        final=await host.RunAsync(dir,endpoint,"loopback-harness",null,"rainbow-dash",
           "Implement normalize.cjs and verify it against the existing tests. Report the observed results.",[],
           (title,details)=>{
               if(title=="Изменить "+file && details.Contains("exports.normalize") ||
                  title=="Изменить uncertified.txt" && kind=="stale" && details.Contains("post-test edit"))return Task.FromResult(true);
               if(title.Contains("команду") && details.Contains("\n\n"+command+"\n\n",StringComparison.Ordinal)){
                   reviewedCommand++; return Task.FromResult(kind!="denied");
               }
               throw new InvalidOperationException("Unplanned tool approval: "+title);
           }, (name,detail)=>{
               if(name=="verified_completion") completed++;
               if(name=="partial") partial++;
               if(name=="result" && detail=="file_write · готово") saves++;
               if(name=="result" && detail.StartsWith("bash · ")) {tested++;if(detail=="bash · не выполнено")toolErrors++;if(kind=="external")File.WriteAllText(Path.Combine(dir,file),"external edit after verification");if(kind=="stopped")manual.Cancel();}
           },manual.Token);
    }catch(OperationCanceledException) when(kind=="stopped" && manual.IsCancellationRequested && !limit.IsCancellationRequested){stopped=true;}
    if(limit.IsCancellationRequested)throw new TimeoutException("Provider/host did not stop in time");
    if(File.ReadAllText(Path.Combine(dir,file))!=(kind=="external"?"external edit after verification":code) || saves!=(kind=="stale"?2:1) ||
       (kind=="stale") != File.Exists(Path.Combine(dir,"uncertified.txt")) || reviewedCommand!=1 || tested!=1 || toolErrors!=(kind is "failing" or "empty-report-red" or "denied"?1:0))
        throw new IOException($"Expected approved disk write and command review, got saves={saves}, reviewed={reviewedCommand}, results={tested}, toolErrors={toolErrors}.");
    if(kind=="stopped"){
        if(!stopped || completed!=0 || partial!=0 || final!="")throw new IOException("Stop incorrectly became a completion.");
    } else if(kind=="valid-report"){
        if(completed!=0 || partial!=0 || !final.Contains("NORM-REPORT"))throw new IOException("Real authored final not retained: "+final);
    } else if (failedReports==0 || kind is ("verified" or "empty-report-green") && (completed!=1 || partial!=0 || !final.Contains("node --test",StringComparison.Ordinal))
                || kind is not ("verified" or "empty-report-green") && (completed!=0 || partial!=1))
        throw new IOException($"completion={completed}, partial={partial}, model reporting failures={failedReports}; returned: {final}");
    Console.WriteLine($"PASS {kind}: saved={saves}, check decisions={reviewedCommand}, verified={completed}, partial={partial}, stop={stopped}; real host, deterministic loopback only.");
}
