using Canterlot.Studio;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;
using ConexyAI.Configuration;
using ConexyAI.Contract;
using ConexyAI.Model;
using ConexyAI.Repository;
using ConexyAI.Service;
using ConexyAI.Service.Web;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

internal static class Program
{
    internal const string Revision = "ad30a756dcbf4645275d90815432a26a42fbe92b";
    static readonly HashSet<string> Supported = ["grep","glob","file_read","file_write","str_replace_editor","workspace_list_files","bash","web_search","fetch_web_page"];
    static readonly object OutputLock = new();
    static readonly JsonSerializerOptions Wire = new(){ Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static void Emit(object packet) { lock(OutputLock) { Console.WriteLine(JsonSerializer.Serialize(packet, Wire)); Console.Out.Flush(); } }
    internal static string Field(JsonElement packet, string name, int maximum, bool required=true)
    {
        if (!packet.TryGetProperty(name, out var item))
            return !required ? "" : throw new InvalidDataException();
        if (item.ValueKind == JsonValueKind.Null && !required) return "";
        if(item.ValueKind != JsonValueKind.String) throw new InvalidDataException();
        var value = item.GetString()!;
        if(value.Length>maximum || (required && string.IsNullOrWhiteSpace(value))) throw new InvalidDataException();
        return value;
    }
    static Uri Endpoint(string input)
    {
        if(input.Any(char.IsWhiteSpace) || input.Contains('\\') || input.Contains('?') || input.Contains('#') ||
           !Uri.TryCreate(input, UriKind.Absolute, out var u) || !string.IsNullOrEmpty(u.UserInfo) ||
           (u.Scheme != "https" && !(u.Scheme == "http" && u.Host is "localhost" or "127.0.0.1" or "[::1]")))
            throw new InvalidDataException();
        return u;
    }
    public static async Task<int> Main()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var input = new BoundedInput(Console.OpenStandardInput());
        Emit(new {type="hello",protocol=1,engine="ConexyAgentRunner",upstream=Revision,product="Canterlot Studio"});
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        string? scratch = null;
        try
        {
            var startLine=await input.Next(cts.Token) ?? throw new InvalidDataException();
            using var start=JsonDocument.Parse(startLine);
            var msg=start.RootElement;
            if(Field(msg,"type",24)!="start" || msg.GetProperty("protocol").GetInt32()!=1) throw new InvalidDataException();
            var workspace=Field(msg,"workspace",4096);
            if(!Path.IsPathFullyQualified(workspace) || workspace.StartsWith(@"\\") || workspace.StartsWith("//")) throw new InvalidDataException();
            var prompt=Field(msg,"prompt",90000); var persona=Field(msg,"persona",14000,false);
            int? personaIndex=null;
            if(msg.TryGetProperty("personaIndex",out var pn)){
                if(!pn.TryGetInt32(out int idx) || idx is <0 or >10)throw new InvalidDataException();
                personaIndex=idx;
            }
            // Old protocol-1 callers may supply a roster index or an allowlisted display name.
            var id=Field(msg,"personaId",80,false);
            var voice = id.Length != 0 ? CharacterVoice.ById(id) ?? throw new InvalidDataException("Unknown character ID.") :
                personaIndex is int n ? CharacterVoice.ByIndex(n) : CharacterVoice.LegacyName(persona.Split(',',2)[0].Trim());
            if(id.Length != 0 && personaIndex is int legacy && CharacterVoice.ByIndex(legacy)?.Id != id) throw new InvalidDataException("Conflicting character IDs.");
            var preference=Field(msg,"styleNote",2000,false);
            var stage=Field(msg,"stage",20,false);
            if(stage is not ("" or "single" or "plan" or "implement" or "review" or "test")) throw new InvalidDataException();
            var model=Field(msg,"model",240); var key=Field(msg,"key",8192,false);
            var uri=Endpoint(Field(msg,"endpoint",2048));
            var mode=Field(msg,"mode",32); // unknown modes cannot silently become writable
            bool chat=mode is "chat" or "chat_only";
            if(!chat && mode is not ("code" or "agent" or "task" or "plan" or "readonly")) throw new InvalidDataException();
            var team=TeamContext.FromWire(msg,voice?.Id??"",stage,mode);
            var allowed=new HashSet<string>(StringComparer.Ordinal);
            if(msg.TryGetProperty("tools",out var tools))
            {
                if(tools.ValueKind != JsonValueKind.Array || tools.GetArrayLength()>30) throw new InvalidDataException();
                foreach(var tool in tools.EnumerateArray()) if(tool.GetString() is string t && Supported.Contains(t) && (!chat || t is "web_search" or "fetch_web_page")) allowed.Add(t);
            }
            if(stage=="test") {if(team?.MemberId!="fluttershy") throw new InvalidDataException();allowed.IntersectWith(["grep","glob","file_read","workspace_list_files","bash"]);}
            if(team!=null) allowed.ExceptWith(["web_search","fetch_web_page"]);
            if(mode is "plan" or "readonly") allowed.IntersectWith(["grep","glob","file_read","workspace_list_files"]);
            var history=new List<ChatMessage>();
            if(msg.TryGetProperty("history",out var h))
            {
                if(h.ValueKind!=JsonValueKind.Array || h.GetArrayLength()>100) throw new InvalidDataException();
                foreach(var pair in h.EnumerateArray())
                {
                    var role=Field(pair,"role",12);
                    if(role is not ("user" or "assistant")) throw new InvalidDataException();
                    history.Add(new ChatMessage(role, Field(pair,"content",48000,false)));
                }
            }
            scratch=Directory.CreateTempSubdirectory("canterlot-turn-").FullName;
            var hub=LocalServices.Hub(Emit);
            TurnPicture? picture=null;
            if(msg.TryGetProperty("picture",out var pic) && pic.ValueKind!=JsonValueKind.Null){
                picture=new TurnPicture(Field(pic,"id",32),Field(pic,"jpeg",((TurnPicture.Limit+2)/3)*4));
                picture.Validate(uri.AbsoluteUri,model);
            }
            if(team!=null && picture!=null) throw new InvalidDataException("Team pictures are not supported.");
            var bus=new ToolPipe(Emit,team?.IsWorker==true,team==null && stage=="single");
            using var http=new HttpClient(new BoundedTransport(uri,bus,new SocketsHttpHandler{AllowAutoRedirect=false,UseProxy=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(15),MaxResponseHeadersLength=32}));
            var routes=LocalServices.Routes(uri,model,key);
            var llm=new LocalModelView(new ConexyLlmClient(http,NullLogger<ConexyLlmClient>.Instance,Options.Create(new AiUpstreamOptions()),hub,routes));
            var pump=Task.Run(async ()=>{
                try {
                    while(!cts.IsCancellationRequested)
                    {
                        var raw=await input.Next(cts.Token);
                        if(raw is null) { cts.Cancel(); return; }
                        using var d=JsonDocument.Parse(raw); var ev=d.RootElement;
                        if(Field(ev,"type",24)=="cancel") { cts.Cancel(); return; }
                        bus.Receive(ev);
                    }
                } catch { cts.Cancel(); }
            });
            var todos=new ConexyTodoService(hub, NullLogger<ConexyTodoService>.Instance);
            var runner=new ConexyAgentRunner(
                LocalServices.Workspace(scratch,bus.Snapshots),LocalServices.Closed<IConexyVisionService>(),llm,
                LocalServices.Closed<IConexyGitHubService>(),LocalServices.Closed<IConexyEditorService>(),
                LocalServices.Closed<IConexyBashService>(),todos,
                LocalServices.Closed<IWebSearchService>(),hub,
                LocalServices.Closed<IDangerousCommandClassifier>(),LocalServices.Closed<ICommandApprovalClassifier>(),
                LocalServices.Closed<IPendingActionService>(),LocalServices.Budget(bus.Meter),LocalServices.History(voice,history,preference,stage,chat,picture,team),
                NullLogger<ConexyAgentRunner>.Instance,LocalServices.Closed<IDocumentService>(),
                Options.Create(new AgentOptions{ MaxIterations=60,AuditEnabled=!chat && allowed.Contains("file_write"),MaxSelfCorrectionAttempts=2,ContextWindowTokens=32768,ContextReservedTokens=4096 }),
                LocalServices.Closed<IWebPageFetcher>(),LocalServices.Closed<IChatSearchRepository>(),routes:routes)
            {
                LocalWorkerGuidance=team?.IsWorker==true ? voice!.Guidance+"\n"+team.Guidance+"\n"+LocalServices.ToolGuide : null,
                LocalWorkerMayWrite=team?.IsWorker==true && stage=="implement",
                LocalCapability=tool=>allowed.Contains(tool) || (!chat && allowed.Count>0 && tool=="todo_write"),
                LocalDispatch=(call,ct)=>bus.Call(call,ct)
            };
            // A read-only coordinator reviews the *whole team*, but its isolated runner only
            // observes this phase. The Coder no-edits gate would incorrectly negate earlier
            // workers' confirmed writes. Cowork supports the same allowlisted file reads
            // without a write obligation; normal write/command phases keep their profiles.
            bool advisoryCoordinator=team is not null && !team.IsWorker && stage is ("plan" or "review");
            var job=new ConexyJob(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),chat||advisoryCoordinator?ConexyModelType.ConexyCowork:ConexyModelType.ConexyCoder,prompt,Incognito:true);
            if(team?.IsWorker==true){
                // Use the ORIGINAL Conexy worker loop, presets, progress monitor and identity,
                // not another model call that merely imitates the worker in a prompt.
                // A cloud scope-factory / server job pool is neither needed nor authorized here.
                var identity = new AgentIdentity(team.MemberId,team.Role,Array.Empty<string>());
                var brief=LocalServices.WorkerBrief(prompt,history);
                var workerAnswer=await runner.RunWorkerAsync(job,identity,brief,cts.Token,
                    preset:team.Advisory && team.Stage!="test" ? WorkerPreset.Reviewer : WorkerPreset.Default);
                cts.Token.ThrowIfCancellationRequested();
                if(bus.StrategyStalled){Emit(new{type="error",outcome="strategy_stalled"});return 2;}
                Emit(new {type="done",text=workerAnswer,status="completed"});
                return 0;
            }
            var context=new ConversationContext(job.TaskId,job.ChatId,job.UserId,runner.GetSystemPrompt(job.ModelType),prompt,Incognito:true,AuxiliaryContext:false);
            // The desktop owns the filesystem and test receipts. This side only declares whether
            // the core actually ended while trying to close a turn, with no outstanding planned actions.
            bool ReportEligible() => !chat && team==null && stage=="single" && !bus.StrategyStalled &&
                todos.Get(job.TaskId).All(item=>item.Status=="completed");
            string answer;
            try {answer=await runner.RunLoopAsync(job,context,cts.Token);}
            catch(Exception e) when(e is SafeUserFacingException or UpstreamBusyException or LocalRequestBudgetException or HttpRequestException){
                cts.Token.ThrowIfCancellationRequested();
                Emit(new {type="error",outcome=bus.StrategyStalled?"strategy_stalled":"report_unavailable",allowEvidenceReport=ReportEligible()});
                return 2;
            }
            cts.Token.ThrowIfCancellationRequested();
            var outcome=bus.StrategyStalled?"strategy_stalled":runner.LastOutcome?.Code??"failed";
            if(outcome!="completed") { Emit(new {type="error",text="Core ended without completing the task.",outcome,allowEvidenceReport=(outcome is "token_budget" or "forced_final") && ReportEligible()}); return 2; }
            if(!chat && team==null && stage=="single" && (!runner.LocalHasFinalReport || string.IsNullOrWhiteSpace(answer))){
                Emit(new {type="error",outcome="empty_report",allowEvidenceReport=ReportEligible()});return 2;
            }
            Emit(new {type="done",text=bus.Meter.LocalReport(answer),status="completed"});
            return 0;
        }
        catch(OperationCanceledException) {Emit(new {type="done",text="",status="cancelled"});return 3;}
        catch(Exception ex) { Emit(new {type="error",text="Core failed",code=ex.GetType().Name}); return 2; }
        finally
        {
            cts.Cancel();
            // The host never writes to the selected project. No recursive deletion of user material.
            if(scratch!=null) try{Directory.Delete(scratch,recursive:false);}catch(IOException){}
        }
    }
}
internal sealed class BoundedInput(Stream input)
{
    readonly byte[] buf=new byte[4096]; int pos,len;
    public async Task<string?> Next(CancellationToken ct)
    {
        using var line=new MemoryStream();
        while(true)
        {
            if(pos>=len) {len=await input.ReadAsync(buf,ct); pos=0; if(len==0) return line.Length==0?null:throw new InvalidDataException();}
            var end=Array.IndexOf(buf,(byte)'\n',pos,len-pos);
            var n=(end<0?len:end)-pos;
            if(line.Length+n>1024*1024) throw new InvalidDataException();
            line.Write(buf,pos,n); pos+=n;
            if(end>=0){pos++;return new UTF8Encoding(false,true).GetString(line.GetBuffer(),0,(int)line.Length).TrimEnd('\r');}
        }
    }
}
internal sealed class TurnMeter
{
    internal const long Limit=96000;
    long used;
    int reserve,unknown;
    internal long Used=>Interlocked.Read(ref used);
    internal bool Exhausted=>Used>=Limit;
    internal string LocalReport(string answer){
        if(!Exhausted)return answer;
        const string prefix="Лимит токенов вашего тарифа исчерпан (доступно: ";
        const string suffix="оформите подписку или дождитесь сброса лимита (";
        int start=answer.LastIndexOf(prefix,StringComparison.Ordinal);
        if(start<0)return answer;
        int end=answer.IndexOf(" UTC).",start,StringComparison.Ordinal);
        if(end<0||end-start>400||!answer[start..end].Contains(suffix,StringComparison.Ordinal))return answer;
        return answer[..start]+"Достигнут локальный лимит хода Canterlot. Проверьте итог и список незавершённых действий."+
            answer[(end+" UTC).".Length)..];
    }
    internal long Record(long tokens){
        if(tokens<0)throw new InvalidDataException();
        if(tokens==0){
            Volatile.Write(ref unknown,1);
            tokens=Math.Max(1,Limit-Used);
        }
        // Never discard an already received reply. Cap the next outgoing request.
        Interlocked.Add(ref used,Math.Min(tokens,Limit+1));
        return tokens;
    }
    internal bool AllowNext(bool savedSolo){
        if(!Exhausted)return true;
        return savedSolo && Volatile.Read(ref unknown)==0 && Used<128000 &&
               Interlocked.Increment(ref reserve)<=2;
    }
}
internal sealed class ToolPipe(Action<object> emit,bool worker=false,bool solo=false)
{
    internal readonly TurnMeter Meter=new();
    internal bool StrategyStalled=>guard.Stalled;
    internal bool CanRequest()=>Meter.AllowNext(solo && !Snapshots.IsEmpty);
    internal readonly ConcurrentDictionary<string,string> Snapshots=new(StringComparer.Ordinal);
    // A worker repeating the same read never earns extra model requests.
    readonly HashSet<string> progress=new(StringComparer.Ordinal);
    int allowance=12;
    internal int Allowance=>Volatile.Read(ref allowance);
    readonly LocalDispatchGuard guard=new(worker);
    readonly SemaphoreSlim serial=new(1,1);
    readonly ConcurrentDictionary<string,TaskCompletionSource<JsonElement>> waits=new();
    public void Receive(JsonElement ev)
    {
        if(Program.Field(ev,"type",24)!="tool_result" || !waits.TryRemove(Program.Field(ev,"id",80),out var t)) throw new InvalidDataException();
        t.TrySetResult(ev.Clone());
    }
    public async Task<ConexyToolResult> Call(LlmToolCall call,CancellationToken ct)
    {
        await serial.WaitAsync(ct);
        var id=Guid.NewGuid().ToString("N");var promise=new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        try{
            ct.ThrowIfCancellationRequested();
            if(call.Function.Arguments.Length>128000) return new(call.Id,"Tool arguments too large.",true);
            using var doc=JsonDocument.Parse(call.Function.Arguments); if(doc.RootElement.ValueKind!=JsonValueKind.Object) return new(call.Id,"Invalid tool arguments.",true);
            if(Meter.Exhausted)return new(call.Id,"Tool budget exhausted. Stop tool calls. Summarize actual changes, checks and limitations now.",true);
            if(guard.Before(call) is { } refusal) return refusal;
            waits[id]=promise; emit(new {type="tool",id,name=call.Function.Name,args=doc.RootElement});
            var m=await promise.Task.WaitAsync(ct); bool error=m.GetProperty("error").GetBoolean();
            var result=new ConexyToolResult(call.Id,Program.Field(m,"output",128000,false),error){CommandExecuted=call.Function.Name=="bash" && m.TryGetProperty("executed",out var x) && x.ValueKind==JsonValueKind.True};
            bool didSave=false;
            if(!error && call.Function.Name is ("file_write" or "str_replace_editor") &&
               m.TryGetProperty("snapshot",out var saved) && saved.ValueKind==JsonValueKind.String &&
               doc.RootElement.TryGetProperty("path",out var path) && path.ValueKind==JsonValueKind.String)
                {Snapshots[path.GetString()!]=saved.GetString()!;didSave=true;}
            if(!error && !result.Output.StartsWith("Unchanged since",StringComparison.Ordinal)){
                var identity=call.Function.Name+"\n"+result.Output;
                if(call.Function.Name is "file_write" or "str_replace_editor")identity+="\n"+call.Function.Arguments;
                var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
                if(progress.Add(hash)&&progress.Count>1)
                    Volatile.Write(ref allowance,Math.Min(64,12+4*(progress.Count-1)));
            }
            guard.After(call,result,didSave);
            if(guard.Stalled) return result with {Output=result.Output+"\n"+FailedStrategyGuard.Stop};
            if(solo && !Snapshots.IsEmpty && (Meter.Used>=70000 || (error && call.Function.Name=="bash" && !result.CommandExecuted)))
                return result with {Output=result.Output+"\nClose this turn now with the verified changes and any missing checks. Do not retry denied commands."};
            return result;
        } finally { waits.TryRemove(id,out _);serial.Release(); }
    }
}
internal sealed class LocalRequestBudgetException(string reason):Exception(reason);
internal sealed class BoundedTransport(Uri root,ToolPipe bus,HttpMessageHandler inner):DelegatingHandler(inner)
{
    int calls;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
    {
        var want=new Uri(root.ToString().TrimEnd('/')+"/chat/completions");
        if(req.RequestUri!=want || req.Method!=HttpMethod.Post)throw new InvalidDataException("Unexpected request destination.");
        if(bus.StrategyStalled)throw new LocalRequestBudgetException("Repeated failed strategy.");
        if(Interlocked.Increment(ref calls)>bus.Allowance || !bus.CanRequest())throw new LocalRequestBudgetException("Local request budget reached.");
        var res=await base.SendAsync(req,ct);
        // Keep real production SSE streaming: apply byte bound without pre-buffering response.
        if(res.Content.Headers.ContentLength>4*1024*1024){res.Dispose();throw new InvalidDataException("Response limit.");}
        var copy=new HttpResponseMessage(res.StatusCode);
        // 'res' must remain alive while its stream is consumed; ownership transfers to the capped stream.
        Stream stream;
        try {stream=await res.Content.ReadAsStreamAsync(ct);} catch {res.Dispose();throw;}
        copy.Content=new StreamContent(new CappedStream(stream,res));
        foreach(var h in res.Content.Headers) copy.Content.Headers.TryAddWithoutValidation(h.Key,h.Value);
        return copy;
    }
}
internal sealed class CappedStream(Stream source,HttpResponseMessage owner):Stream
{
    long remaining=4*1024*1024;
    int Count(int n){if((remaining-=n)<0)throw new InvalidDataException("Response limit.");return n;}
    public override int Read(byte[] b,int o,int c)=>Count(source.Read(b,o,c));
    public override async Task<int> ReadAsync(byte[] b,int o,int c,CancellationToken ct)=>Count(await source.ReadAsync(b.AsMemory(o,c),ct));
    public override async ValueTask<int> ReadAsync(Memory<byte> b,CancellationToken ct=default)=>Count(await source.ReadAsync(b,ct));
    protected override void Dispose(bool disposing){if(disposing)owner.Dispose();base.Dispose(disposing);}
    public override bool CanRead=>true;public override bool CanSeek=>false;public override bool CanWrite=>false;
    public override long Length=>throw new NotSupportedException();public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
    public override void Flush(){}public override long Seek(long x,SeekOrigin o)=>throw new NotSupportedException();
    public override void SetLength(long x)=>throw new NotSupportedException();public override void Write(byte[] b,int o,int c)=>throw new NotSupportedException();
}
