using ConexyAI.Contract;
using System.Text.Json;

static LlmToolCall Call(string name,object args)=>new(Guid.NewGuid().ToString("N"),"function",new(name,JsonSerializer.Serialize(args)));
static void Check(bool ok,string detail){if(!ok)throw new InvalidOperationException(detail);}
static void Execute(LocalDispatchGuard guard,LlmToolCall c,string output,bool error=false,bool executed=false){
    var refusal=guard.Before(c);Check(refusal is null,$"unexpected refusal for {c.Function.Name}: {refusal?.Output}");
    guard.After(c,new(c.Id,output,error){CommandExecuted=executed});
}
foreach(bool worker in new[]{false,true}){
    var guard=new LocalDispatchGuard(worker);
    Check(guard.Before(Call("file_read",new{path="demo.md",offset="five"})) is {IsError:true},"model argument type error must not terminate the local host");
    var read=Call("file_read",new{path="demo.md"});
    Execute(guard,read,"line one");
    Check(guard.Before(read) is { IsError:false },"cached reference, no second execution");
    Check(guard.Before(read) is { IsError:true },"persistent same-read refusal");
    Execute(guard,Call("file_write",new{path="demo.md",content="new"}),"File changed externally",true);
    Execute(guard,read,"changed outside workspace viewer");
    Execute(guard,Call("bash",new{command="dotnet --version"}),"failed",true,true);
    Execute(guard,read,"changed while command ran");
    var pages=new LocalDispatchGuard(worker);string? cursor=null;
    for(int i=1;i<=8;i++){
        var c=Call("file_read",new{path="long.md",cursor,limit=1});string next=(i*8).ToString();
        Execute(pages,c,$"line {i}\n[... строки {i}–{i} из 20; дальше: cursor=\"{next}\" ...]");cursor=next;
    }
    Check(pages.Before(Call("file_read",new{path="long.md",offset=1,limit=2})) is {IsError:true},"arbitrary reread after eight pages");
    var writes=new LocalDispatchGuard(worker);
    for(int i=0;i<6;i++)Execute(writes,Call("file_write",new{path="data.md",content="version"+i}),"Сохранено: data.md "+i);
    Check(writes.Before(Call("file_write",new{path="data.md",content="seventh"})) is{IsError:true},"six full rewrites, seventh blocked");
    Execute(writes,Call("file_write",new{path="data.md",append=true,content="tail"}),"appended");
    Execute(writes,Call("str_replace_editor",new{path="data.md",old_str="version5",new_str="version6",command="str_replace"}),"replaced");
    if(worker){
        var shells=new LocalDispatchGuard(true);var build=Call("bash",new{command="dotnet --version"});
        for(int i=0;i<3;i++)Execute(shells,build,"10.0.100",false,true);
        Check(shells.Before(build) is{IsError:true},"real worker identical successful shell bounded without invoking command again");
    }
}
Console.WriteLine("PASS: lead/worker cached-read refusal, stale snapshot recovery, shell invalidation, legitimate paging, write churn, incremental edits and worker shell loop.");

// Replay the seven incomplete 0.5.2 usage totals. Recording the final response must not throw.
foreach(long total in new long[]{97191,96557,97903,102819,105933,100657,102266}){
    var meter=new TurnMeter();
    var budget=LocalServices.Budget(meter);
    await budget.RecordAgentTokensAsync(Guid.Empty,default,new LlmTokenUsage(CachedInput:90000));
    Check(meter.AllowNext(false),"Below threshold");
    var charge=await budget.RecordAgentTokensAsync(Guid.Empty,default,new LlmTokenUsage(Output:total-90000));
    Check(charge==total-90000 && meter.Used==total && !meter.AllowNext(false),"Keep completed reply without another ordinary call");
    Check(meter.AllowNext(true)&&meter.AllowNext(true)&&!meter.AllowNext(true),"Bounded closing reserve");
}
var unknown=new TurnMeter();
unknown.Record(0);
Check(!unknown.AllowNext(true),"Missing accounting cannot use reserve");
var ceiling=new TurnMeter();
ceiling.Record(96000);
Check(ceiling.AllowNext(true),"Closing request at threshold");
ceiling.Record(32000);
Check(!ceiling.AllowNext(true),"No additional request at reserve ceiling");
Console.WriteLine("PASS 0.5.2 overrun replay, final reply retained, request reserve and missing usage.");
var notice="Лимит токенов вашего тарифа исчерпан (доступно: 96000, израсходовано за запуск: 108584), но задачу я доделал. Чтобы продолжить работу, оформите подписку или дождитесь сброса лимита (28.12.2026 19:50 UTC).";
var shown=ceiling.LocalReport("before\n"+notice+"\nafter");
Check(shown.StartsWith("before\n")&&shown.EndsWith("\nafter")&&!shown.Contains("подписку")&&shown.Contains("Canterlot"),"Local reporting must preserve the answer without upstream billing text");
Check(new TurnMeter().LocalReport(notice)==notice,"Unrelated text must be unchanged");
foreach(bool worker in new[]{false,true}){
    var guard=new LocalDispatchGuard(worker);
    var one=Call("bash",new{command="build  --verify",description="one"}); var two=Call("bash",new{command="build --verify",description="two"});
    Execute(guard,one,"exit 1\ncompiler error",true,true); Execute(guard,two,"exit 1\ndifferent timing",true,true);
    Check(guard.Before(two) is{IsError:true,Output:FailedStrategyGuard.Change},"same failed intent, changed presentation not a new job");
    Execute(guard,Call("file_read",new{path="fix.cs"}),"new evidence");
    Check(guard.Before(one) is{IsError:true},"reading does not grant failed command retry");
    var save=Call("file_write",new{path="fix.cs",content="corrected"});
    Check(guard.Before(save)==null,"alternative available");
    guard.After(save,new(save.Id,"Сохранено: fix.cs",false),saved:true);
    Execute(guard,one,"exit 0",false,true);
    Check(!guard.Stalled,"actual save opens a fresh attempt");
}
var failing=new LocalDispatchGuard(false);
var action=Call("bash",new{command="example-test"});
Execute(failing,action,"exit 1",true,true); Execute(failing,action,"exit 2",true,true);
for(int i=0;i<3;i++)Check(failing.Before(action) is {IsError:true},"no repeated side effect");
Check(failing.Stalled,"ignoring alternatives must close stage");
var many=new LocalDispatchGuard(false);
for(int i=0;i<8;i++)Execute(many,Call("bash",new{command=$"verify target{i}"}),"exit 1",true,true);
Check(many.Stalled,"different actions cannot spend indefinitely with zero progress");
string sample=string.Concat(Enumerable.Repeat("fixture detail row 0123456789\n",100));
var baseline=new List<ChatMessage>{new("system","RULE"),new("user","TASK"),new("assistant",null,[action]),
    new("tool",sample,ToolCallId:action.Id),new("assistant",null,[action with{Id="second"}]),new("tool",sample,ToolCallId:"second")};
var reduced=LocalModelView.Messages(baseline);
Check(reduced.Count==baseline.Count&&baseline[3].Text==sample&&reduced[3].Text!=sample&&reduced[3].ToolCallId==action.Id&&reduced[5].Text==sample
    &&reduced[1].Text=="TASK"&&reduced[0].Text=="RULE"&&reduced[4]==baseline[4],"no lost facts or tool IDs, complete last copy, intact task, roles, original transcript");
static int Size(object o)=>JsonSerializer.SerializeToUtf8Bytes(o).Length;
var schemas=ConexyAI.Service.AgentToolCatalog.Build().Where(x=>new[]{"bash","read","write","edit","grep","glob","workspace_list_files"}.Contains(JsonSerializer.SerializeToElement(x).GetProperty("function").GetProperty("name").GetString())).ToList();
var compactSchemas=LocalModelView.Tools(schemas);
var localShell=compactSchemas!.Select(x=>JsonSerializer.SerializeToElement(x).GetProperty("function")).Single(x=>x.GetProperty("name").GetString()=="bash").GetProperty("parameters");
var props=localShell.GetProperty("properties");Check(!props.TryGetProperty("run_in_background",out _)&&!props.TryGetProperty("timeout_seconds",out _)&&localShell.GetProperty("required").EnumerateArray().All(k=>props.TryGetProperty(k.GetString()!,out _)),"offered shell schema must only require supported properties");
var oldBytes=Size(new{messages=baseline,tools=schemas});var newBytes=Size(new{messages=reduced,tools=compactSchemas});
Check(newBytes<oldBytes && compactSchemas?.Count==schemas.Count,"redundant local metadata and duplicate result reduced");
Console.WriteLine($"PASS bounded strategy changes, exact evidence retained; duplicate-output 7-tool fixture wire bytes {oldBytes} -> {newBytes}, not provider usage.");
