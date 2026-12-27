using ConexyAI.Contract;
using ConexyAI.Desktop.Tools;
using ConexyAI.Service;

internal sealed class FailedStrategyGuard
{
    // One instance per stage. Hashing or inspecting code/output is not a substitute for
    // execution evidence: only actual failed dispatches start a streak.
    readonly record struct Route(string Tool, string Target);
    readonly Dictionary<Route,int> failures = new();
    readonly HashSet<Route> wasRefused = new();
    readonly HashSet<(string Path,string Output)> newReads = new();
    int ignored, noProgress;
    internal bool Stalled { get; private set; }

    internal const string Change = "Strategy blocked: repeated failure without new evidence. Do not retry this route. " +
        "Use a different tool to inspect the cause, make a reviewed correction, or report the blocker.";
    internal const string Stop = "This stage stopped: repeated failed actions without progress. Report the blocker and unverified work.";

    static Route? Key(string tool,ToolArgs args)
    {
        if (tool=="bash" && args.Str("command") is {Length:>0} cmd)
            return new(tool,AgentLoopGuard.ShellIntentKey(cmd.Trim()));
        // Scope edit failures to the same file AND operation. A switch from write to
        // a surgical edit remains possible; a different file is not blacklisted.
        if (tool is ("file_write" or "str_replace_editor") && args.Str("path") is {Length:>0} p)
            return new(tool,p.Replace('\\','/'));
        return null;
    }
    internal string? Refuse(string tool,ToolArgs args)
    {
        if (Stalled) return Stop;
        if (Key(tool,args) is not { } route || failures.GetValueOrDefault(route)<2) return null;
        // First refusal makes the alternative explicit; ignoring two such refusals
        // closes the stage instead of letting the model spend the transport ceiling.
        if (!wasRefused.Add(route) && ++ignored>=2) Stalled=true;
        return Stalled ? Stop : Change;
    }
    internal void Record(string tool,ToolArgs args,ConexyToolResult result,bool saved)
    {
        if (saved) {
            failures.Clear();wasRefused.Clear();newReads.Clear();ignored=noProgress=0;
            return;
        }
        var route=Key(tool,args);
        if (result.IsError) {
            if(route is { } key) failures[key]=failures.GetValueOrDefault(key)+1;
            // Many differently spelled failed actions are not progress either. This cap
            // also applies to failed reads/invalid paths that never form a semantic pair.
            if (++noProgress>=8) Stalled=true;
            return;
        }
        if(tool=="file_read" && args.Str("path") is { } path &&
           newReads.Add((path,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(result.Output)))))){
            path=path.Replace('\\','/');
            foreach(var kind in new[]{"file_write","str_replace_editor"}) {
                Route target=new(kind,path); failures.Remove(target); wasRefused.Remove(target);
            }
            noProgress=0;
        }
        if (result.CommandExecuted && !result.IsError && route is { } verified) {
            failures.Remove(verified);wasRefused.Remove(verified);noProgress=0;
        }
    }
}
