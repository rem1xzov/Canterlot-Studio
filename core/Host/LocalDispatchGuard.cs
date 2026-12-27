global using ConexyAI.Shared;
using ConexyAI.Contract;
using ConexyAI.Service;
using ConexyAI.Desktop.Tools;

// The engine host deliberately has no access to the actual project. The native tool
// boundary performs exact existing-file/read-before-edit and optimistic write checks.
internal sealed class LocalDispatchGuard(bool worker)
{
    readonly ReadLoopGuard reads = new();
    readonly WriteChurnGuard churn = new();
    readonly AgentLoopGuard? repeat = worker ? new() : null; // RunLoopAsync already owns this gate; RunWorkerAsync only monitors.
    readonly FailedStrategyGuard strategy = new();
    internal bool Stalled => strategy.Stalled;
    const string ChangeHint = "Файл уже многократно перезаписан. Проверьте результат и примените точечную правку через str_replace_editor.";
    public ConexyToolResult? Before(LlmToolCall call)
    {
        try{return BeforeValidated(call);}
        catch(Exception ex) when(ex is InvalidOperationException or ToolException){return new(call.Id,"Недопустимые аргументы инструмента. Проверьте типы и формат параметров.",true);}
    }
    ConexyToolResult? BeforeValidated(LlmToolCall call)
    {
        var tool=call.Function.Name;var raw=call.Function.Arguments;var args=ToolArgs.Parse(raw);
        if(strategy.Refuse(tool,args) is { } stop) return new(call.Id,stop,true);
        if(repeat?.Refuse(tool,raw) is { } hit)
            return new(call.Id,hit==AgentLoopGuard.RouteRefusal?"Этот инструмент повторяет ту же ошибку. Смени подход или сообщи о блокировке.":hit,true);
        // Path existence can only be checked by the client that owns the actual workspace.
        if(reads.Refuse(tool,args,_=>false) is { } readRefusal)
            return new(call.Id,readRefusal,true);
        if(!IsAppend(tool,args) && churn.Refuse(tool,args)!=null)
            return new(call.Id,ChangeHint,true);
        if(reads.AlreadyInContext(tool,args)!=null){
            reads.RecordRepeatAttempt(tool,args);
            return new(call.Id,"Последний снимок этого окна файла уже есть в контексте. Не запрашивай повтор без необходимости.",false);
        }
        return null;
    }
    public void After(LlmToolCall call,ConexyToolResult result,bool saved=false)
    {
        var tool=call.Function.Name;var raw=call.Function.Arguments;var args=ToolArgs.Parse(raw);
        strategy.Record(tool,args,result,saved);
        repeat?.Record(tool,raw,result.Output,result.IsError);
        if(AgentLoopGuard.IsShellTool(tool) && result.CommandExecuted)reads.Reset();
        if(result.IsError){
            // After a stale write, reacquiring the actual file must not return a reference to its older snapshot.
            if(AgentLoopGuard.IsEditTool(tool)) reads.Reset();
            return;
        }
        // Result comes from our own native workspace service, never from a model status claim.
        if(AgentLoopGuard.IsEditTool(tool) && result.Output=="Без изменений.")return;
        reads.Record(tool,args,result.Output);
        if(!IsAppend(tool,args))churn.Record(tool,args);
    }
    static bool IsAppend(string tool,ToolArgs args)=>tool=="file_write" && args.Bool("append")==true;
}

// Only the upstream value/parser and guards are linked. The original Desktop PathGuard
// also declares this exception, but importing that class would pull in an unrelated desktop shell.
namespace ConexyAI.Desktop.Tools { public sealed class ToolException(string message):Exception(message); }
