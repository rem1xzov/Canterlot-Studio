using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Canterlot.Studio;

// Per-turn ledger recorded by the trusted local tool executor, before compacting model
// context. Provider prose and stdout by themselves are never evidence of a write or run.
internal sealed class TurnVerification
{
    readonly Dictionary<string,string> saved = new(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
    readonly HashSet<string> failedEdits = new(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
    readonly HashSet<string> failedCommands = new(StringComparer.Ordinal);
    string? check;
    internal int Saves {get; private set;}
    internal bool? LastCommandOk {get; private set;}
    internal void Record(string tool,JsonElement args,ToolResult result){
        if(result.Error)check=null;
        if(tool is ("file_write" or "str_replace_editor") && args.TryGetProperty("path",out var p) && p.ValueKind==JsonValueKind.String){
            string path=p.GetString()!.Replace('\\','/');
            if(result.Error){failedEdits.Add(path);return;}
            if(result.Snapshot!=null){
                Saves++; saved[path]=Hash(result.Snapshot); failedEdits.Remove(path); check=null; LastCommandOk=null;
            }
        }
        if(tool!="bash"||!args.TryGetProperty("command",out var c)||c.ValueKind!=JsonValueKind.String)return;
        string command=c.GetString()!;
        if(result.Error)failedCommands.Add(command);
        if(!result.Executed)return;
        // Even a successful arbitrary shell command could have changed the files after a green run.
        check=null; LastCommandOk=!result.Error;
        if(!result.Error)failedCommands.Remove(command);
        if(Saves>0 && ProjectTestCommand.Passed(args,result.Text,result.Error,result.Executed))check=command.Trim();
    }
    internal string? Report(WorkspaceTools workspace,bool denied){
        if(denied || check==null || failedEdits.Count!=0 || failedCommands.Count!=0 || saved.Count==0 || !saved.All(s=>workspace.MatchesSaved(s.Key,s.Value)))return null;
        return $"Автоотчёт Canterlot: сохранений файлов: {Saves}. После последней правки `{check}` завершилась с кодом 0, тесты прошли. Итоговый ответ модели не получен. Это подтверждает выполненную проверку, но не поведение, которое она не покрывает.";
    }
    internal static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

internal sealed partial class WorkspaceTools
{
    internal bool MatchesSaved(string relative,string digest){
        try{return TurnVerification.Hash(Read(Resolve(relative)))==digest;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException){return false;}
    }
}
