using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Canterlot.Studio;

/// <summary>One desktop turn = one pinned Conexy Coder subprocess. The desktop never selects the next tool or calls a model directly.</summary>
public sealed class StudioHost
{
    public const string CoreRevision = "ad30a756dcbf4645275d90815432a26a42fbe92b";
    readonly Func<ProcessStartInfo> launch;
    public StudioHost() : this(() => {
        var dir = Path.Combine(AppContext.BaseDirectory, "core-host");
        var host = Path.Combine(dir, OperatingSystem.IsWindows()?"Harmony.ConexyHost.exe":"Harmony.ConexyHost");
        if(!File.Exists(host)) throw new InvalidOperationException("Не найдено ядро Conexy. Переустановите полную сборку.");
        return new ProcessStartInfo(host){WorkingDirectory=dir};
    }) { }
    internal StudioHost(Func<ProcessStartInfo> launch) => this.launch=launch;

    public async Task<string> RunAsync(string workspace,string endpoint,string model,string? apiKey,string profile,string prompt,
        IReadOnlyList<(string Role,string Content)> history, Func<string,string,Task<bool>> review, Action<string,string> onEvent,
        CancellationToken token, string stage="single", bool allowWeb=false, VerifiedSearch? search=null, bool legacyEncyclopedia=false, TurnPicture? picture=null, TeamContext? team=null)
    {
        token.ThrowIfCancellationRequested();
        if(stage is not ("single" or "chat" or "plan" or "review" or "implement" or "readonly" or "test")) throw new ArgumentException("Неизвестный режим.");
        workspace=WorkspaceTools.Root(workspace); apiKey??="";
        if(prompt.Length is 0 or >32000 || string.IsNullOrWhiteSpace(prompt) || model.Length is 0 or >240 || model.Any(char.IsControl) || apiKey.Length>8192 || apiKey.Any(char.IsControl)) throw new ArgumentException("Проверьте запрос и настройки модели.");
        if(!Uri.TryCreate(endpoint,UriKind.Absolute,out var uri) || endpoint.IndexOfAny(['\\','?','#'])>=0 || endpoint.Any(char.IsWhiteSpace) || !string.IsNullOrEmpty(uri.UserInfo) || !(uri.Scheme=="https" || uri.Scheme=="http" && uri.Host is "127.0.0.1" or "localhost" or "[::1]")) throw new ArgumentException("Нужен HTTPS или локальный HTTP-адрес модели.");
        picture?.Validate(endpoint,model);
        var redact=new VisibleText(apiKey);
        if(redact.Sensitive(prompt) || redact.Sensitive(model)||redact.Sensitive(endpoint)) throw new InvalidOperationException("В запросе обнаружены учётные данные. Уберите их перед отправкой.");
        var permitted=new List<string>();
        if(stage!="chat") permitted.AddRange(["file_read","workspace_list_files","grep","glob"]);
        if(stage is "single" or "implement") permitted.AddRange(["file_write","str_replace_editor","bash"]);
        if(stage=="test") {if(team?.MemberId!="fluttershy") throw new ArgumentException("Для этого этапа нужен QA-профиль команды."); permitted.Add("bash");}
        if(allowWeb && (search!=null || legacyEncyclopedia) && stage is ("single" or "implement" or "chat")) permitted.AddRange(["web_search","fetch_web_page"]);
        var entries=history.Where(h=>h.Role is "user" or "assistant").TakeLast(40).Reverse().ToArray();
        var buffer=new List<object>();int chars=0;
        foreach(var h in entries){if(h.Content==null || h.Content.Length>32000 || chars+h.Content.Length>(team?.Phase=="work"?16000:48000)) break; chars+=h.Content.Length;buffer.Add(new{role=h.Role,content=redact.Clean(h.Content)});}
        buffer.Reverse(); if(buffer.Count>0 && entries[buffer.Count-1].Role!="user") buffer.RemoveAt(0);
        var voice=CharacterVoice.FromProfile(profile) ?? throw new ArgumentException("Неизвестный профиль.");
        if(team is not null && (team.MemberId!=voice.Id || team.Stage!=stage || allowWeb || picture is not null)) throw new ArgumentException("Состав, разрешения или формат командного хода изменились.");
        var refusals=team?.Refusals??new HashSet<string>(StringComparer.Ordinal);
        bool denied=false;
        async Task<bool> Confirm(string title,string details){
            var digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(title+"\n"+details)));
            if(!refusals.Contains(digest)&&await review(title,details))return true;
            refusals.Add(digest);
            denied=true;
            return false;
        }
        var tools=new WorkspaceTools(workspace,redact,Confirm,allowWeb ? search : null);
        var verification=new TurnVerification();
        var ps=launch(); SafeEnvironment(ps,false); InheritHostRuntime(ps); ps.UseShellExecute=false;ps.CreateNoWindow=true;ps.RedirectStandardOutput=true;ps.RedirectStandardInput=true;ps.RedirectStandardError=true;
        ps.StandardInputEncoding=new UTF8Encoding(false); ps.StandardOutputEncoding=new UTF8Encoding(false,true);
        using var proc=new Process{StartInfo=ps};using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromMinutes(8));
        try {
            proc.Start();
            // No diagnostics or secrets from children enter chat/history. Pipe must always drain.
            _=proc.StandardError.BaseStream.CopyToAsync(Stream.Null,deadline.Token);
            using var interrupt=deadline.Token.Register(()=>Kill(proc));
            var reader=new BoundedFrames(proc.StandardOutput.BaseStream);
            JsonElement hello=await reader.Next(deadline.Token);if(Type(hello)!="hello" || hello.GetProperty("protocol").GetInt32()!=1 || hello.GetProperty("engine").GetString()!="ConexyAgentRunner" || hello.GetProperty("upstream").GetString()!=CoreRevision) throw new InvalidDataException("Несовместимая версия ядра.");
            async Task Send(object m){ var packet=JsonSerializer.Serialize(m); if(Encoding.UTF8.GetByteCount(packet)>1000000) throw new InvalidDataException("Запрос слишком велик."); await proc.StandardInput.WriteLineAsync(packet.AsMemory(),deadline.Token);await proc.StandardInput.FlushAsync(deadline.Token); }
            await Send(new {type="start",protocol=1,workspace,endpoint=uri.AbsoluteUri.TrimEnd('/'),model,key=apiKey,prompt,picture=picture==null?null:new{id=picture.Id,jpeg=picture.Jpeg},history=buffer,personaId=voice.Id,team=team?.Wire(),stage=stage is "readonly"?"plan":stage is "chat"?"single":stage,mode=stage switch {"chat"=>"chat","plan" or "review" or "readonly"=>"readonly",_=>"code"},tools=permitted});
            var recent=new Dictionary<string,int>();
            var calls=new HashSet<string>();var stream=new VisibleStream(redact,s=>onEvent("delta",s));
            while(true){
                deadline.Token.ThrowIfCancellationRequested();var f=await reader.Next(deadline.Token);
                switch(Type(f)){
                    case "status": onEvent("status",redact.Clean(f.GetProperty("text").GetString()??"")[..Math.Min(120,redact.Clean(f.GetProperty("text").GetString()??"").Length)]);break;
                    case "delta":stream.Append(f.GetProperty("text").GetString()??"");break;
                    case "tool":{
                        string id=f.GetProperty("id").GetString()??"", name=f.GetProperty("name").GetString()??"";
                        if(!Guid.TryParseExact(id,"N",out _) || calls.Count>=180 || !calls.Add(id)) throw new InvalidDataException("Некорректный вызов инструмента.");
                        var args=f.GetProperty("args"); var result=new ToolResult("Инструмент не разрешён для этого этапа.",true);
                        if(permitted.Contains(name)){
                            onEvent("tool",name);
                            int previousDenials=refusals.Count;
                            result=await tools.RunAsync(name,args,deadline.Token);
                            verification.Record(name,args,result);
                            team?.NoteToolResult(name,result.Text,result.Error,result.Executed);
                            team?.Record(name,args,redact.Clean(result.Text),result.Error,result.Executed);
                            if(result.Executed && result.Text.Length>4000)
                                result=result with {Text=result.Text[..1600]+"\n[вывод сокращён]\n"+result.Text[^2200..]};
                            if(result.Error && refusals.Count>previousDenials && !result.Executed)
                                result=result with {Text=result.Text+" Do not retry denied actions. Finish with verified facts if blocked."};
                            if(result.Snapshot!=null||result.Executed&&!result.Error)recent.Clear();
                            else if(result.Error||name is "grep" or "glob" or "workspace_list_files" or "file_read"){
                                var signature=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                                    Encoding.UTF8.GetBytes(name+"\n"+args.GetRawText()+"\n"+result.Text)));
                                var times=recent[signature]=recent.GetValueOrDefault(signature)+1;
                                if(times>=3)result=new("Repeated unchanged result. Do not retry this call. Use another approach or report the blocker.",true);
                                else if(times==2&&!result.Error&&name is ("grep" or "glob" or "workspace_list_files"))
                                    result=new("Unchanged since the identical search above. Reuse its results or narrow the pattern.");
                            }
                            onEvent("result",name+" · "+(result.Error?"не выполнено":"готово"));
                        }
                        await Send(new {type="tool_result",id,output=redact.Clean(result.Text),error=result.Error,executed=result.Executed,snapshot=result.Snapshot==null?null:redact.Clean(result.Snapshot)});break;
                    }
                    case "done":
                        if(f.GetProperty("status").GetString()!="completed") throw new OperationCanceledException(deadline.Token);
                        var final=f.GetProperty("text").GetString()??"";string streamed=stream.Finish();
                        return string.IsNullOrEmpty(final)?streamed:VisibleStream.Canonical(final,redact);
                    case "error" when verification.Saves>0||verification.LastCommandOk.HasValue:
                        deadline.Token.ThrowIfCancellationRequested();
                        // No catch-all promotion: an abrupt EOF, cancellation, corrupt frame, unfinished plan or
                        // blocked strategy is not a missing report. Only a typed terminal result from this core qualifies.
                        if(team==null && stage=="single" && f.TryGetProperty("allowEvidenceReport",out var eligible) && eligible.ValueKind==JsonValueKind.True
                           && verification.Report(tools,denied) is string automatic){
                            deadline.Token.ThrowIfCancellationRequested();
                            onEvent("verified_completion","Итог по сохранённым изменениям и тестам");
                            return automatic;
                        }
                        if(team!=null)team.Partial=true;
                        onEvent("partial","Не удалось завершить отчёт");
                        return $"Неполный результат. Ядро не завершило отчёт. Подтверждённых сохранений: {verification.Saves}. "+
                            (verification.LastCommandOk==true?"Последняя команда завершилась успешно.":verification.LastCommandOk==false?"Последняя команда завершилась с ошибкой.":"После изменений проверка не подтверждена.")+
                            (denied?" Часть действий отклонена.":"")+" Выполнение всей задачи не подтверждено.";
                    case "error":throw new InvalidOperationException("Ядро не завершило запрос. Проверьте адрес модели, доступ и журнал действий.");
                    default:throw new InvalidDataException("Недопустимый ответ ядра.");
                }
            }
        } catch(Exception) when(deadline.IsCancellationRequested){token.ThrowIfCancellationRequested();throw new TimeoutException("Ядро не ответило вовремя.");}
        finally {Kill(proc);}
    }
    static string? Type(JsonElement m)=>m.GetProperty("type").GetString();
    internal static void Kill(Process p){try{if(!p.HasExited)p.Kill(entireProcessTree:true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){} }
    // The launcher selects a private .NET root only for this process. Do not copy arbitrary
    // parent environment variables into the harness, nor pass this root to shell tools.
    static void InheritHostRuntime(ProcessStartInfo ps)
    {
        if(!OperatingSystem.IsWindows()) return;
        var bundled=Path.Combine(AppContext.BaseDirectory,"runtime");
        if(File.Exists(Path.Combine(bundled,"dotnet.exe")) && string.Equals(Environment.GetEnvironmentVariable("DOTNET_ROOT_X64"),bundled,StringComparison.OrdinalIgnoreCase)){
            ps.Environment["DOTNET_ROOT_X64"]=bundled;
            return;
        }
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Canterlot Studio Desktop");
        var app=Path.Combine(root,"app"); var runtime=Path.Combine(root,"runtime");
        if(string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),app,StringComparison.OrdinalIgnoreCase)
           && string.Equals(Environment.GetEnvironmentVariable("DOTNET_ROOT_X64"),runtime,StringComparison.OrdinalIgnoreCase)
           && File.Exists(Path.Combine(runtime,"dotnet.exe"))) ps.Environment["DOTNET_ROOT_X64"]=runtime;
    }
    internal static void SafeEnvironment(ProcessStartInfo ps,bool shell){ string[] keys=shell?["SYSTEMROOT","WINDIR","HOME","USERPROFILE","APPDATA","LOCALAPPDATA","TEMP","TMP","TMPDIR","LANG","PATH","PATHEXT"]:["SYSTEMROOT","WINDIR","HOME","USERPROFILE","APPDATA","LOCALAPPDATA","TEMP","TMP","TMPDIR","LANG"];ps.Environment.Clear();foreach(var k in keys) if(Environment.GetEnvironmentVariable(k) is string s) ps.Environment[k]=s;ps.Environment["DOTNET_EnableDiagnostics"]="0";ps.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"]="1";ps.Environment["DOTNET_NOLOGO"]="1"; }
}
internal sealed class BoundedFrames(Stream source){ readonly byte[] buf=new byte[8192];int pos,length,total;
    public async Task<JsonElement> Next(CancellationToken ct){using var line=new MemoryStream();while(true){if(pos>=length){length=await source.ReadAsync(buf,ct);pos=0;if(length==0) throw new EndOfStreamException("Ядро закрыло соединение.");}var e=Array.IndexOf(buf,(byte)10,pos,length-pos);var n=(e<0?length:e)-pos;if((total+=n)>4000000 || line.Length+n>512000) throw new InvalidDataException("Превышен размер ответа.");line.Write(buf,pos,n);pos+=n;if(e>=0){pos++;using var doc=JsonDocument.Parse(line.ToArray());return doc.RootElement.Clone();}}}
}
