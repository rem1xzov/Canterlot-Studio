using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
namespace Canterlot.Studio;
internal sealed record ToolResult(string Text,bool Error=false,bool Executed=false,string? Snapshot=null);
internal sealed partial class WorkspaceTools(string root,VisibleText filter,Func<string,string,Task<bool>> review,VerifiedSearch? search=null)
{
    static readonly UTF8Encoding Utf8=new(false,true);
    readonly Dictionary<string,string?> observed=new(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
    [GeneratedRegex(@"(^[.]|[~:<>""|?*\p{C}]|[. ]$|^(?:con|nul|prn|aux|conin\$|conout\$|clock\$|com[0-9¹²³]|lpt[0-9¹²³])(?:\.|$)|(?:\.pem|\.p12|\.jks|\.keystore|\.ppk|\.key|\.pfx|\.kdbx)$|(?:secret|credential|(?:access|api)[_-]?key|auth)\.(?:json|ya?ml|toml|txt)$|^id_(?:rsa|dsa|ecdsa|ed25519))",RegexOptions.IgnoreCase)]
    private static partial Regex Restricted();
    [GeneratedRegex(@"(?:\u001b\[[0-?]*[ -/]*[@-~]|[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f-\u009f\u061c\u200e\u200f\u202a-\u202e\u2066-\u2069])")]
    private static partial Regex Controls();
    static string SafeDisplay(string s)=>Controls().Replace(s,m=>string.Concat(m.Value.Select(c=>$"\\u{(int)c:X4}")));
    static string Prop(JsonElement a,string k)=>a.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()!:throw new InvalidDataException();
    static int Number(JsonElement a,string k,int fallback,int min,int max){if(!a.TryGetProperty(k,out var v))return fallback;if(!v.TryGetInt32(out var n)||n<min||n>max)throw new InvalidDataException();return n;}
    static bool Bool(JsonElement a,string k)=>a.TryGetProperty(k,out var v)&&v.GetBoolean();
    static void Fields(JsonElement a,params string[] allowed){var seen=new HashSet<string>();foreach(var p in a.EnumerateObject())if(!allowed.Contains(p.Name)||!seen.Add(p.Name))throw new InvalidDataException();}
    internal static string Root(string dir){
        if(!Path.IsPathFullyQualified(dir)||dir.StartsWith("//")||dir.StartsWith(@"\\")||dir.Any(char.IsControl))throw new InvalidDataException("Выберите локальную папку проекта.");
        var path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));var d=new DirectoryInfo(path);
        if(d.Parent==null || !d.Exists || (OperatingSystem.IsWindows()&&new DriveInfo(d.Root.FullName).DriveType is not (DriveType.Fixed or DriveType.Removable)))throw new InvalidDataException("Нужна существующая локальная папка проекта.");
        for(var p=d;p!=null;p=p.Parent)if((p.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Папка проекта не может быть ссылкой.");
        return path;
    }
    string Resolve(string arg,bool allowRoot=false){
        Root(root);if(allowRoot && arg is "" or ".")return root;
        if(arg.Length is 0 or >1024 || Path.IsPathRooted(arg))throw new InvalidDataException();
        var p=root;foreach(var part in arg.Replace('\\','/').Split('/')){if(part.Length is 0 or >240 || Restricted().IsMatch(part) || part.Any(c=>c is '\u202a' or '\u202b' or '\u202c' or '\u202d' or '\u202e'))throw new InvalidDataException();p=Path.Combine(p,part);try{var at=File.GetAttributes(p);if((at&(FileAttributes.ReparsePoint|FileAttributes.Device))!=0)throw new InvalidDataException();}catch(FileNotFoundException){}catch(DirectoryNotFoundException){}}
        return p;
    }
    static string Read(string path,int bound=64000){
        using var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        CheckHandle(fs.SafeFileHandle,path);
        if(fs.Length>bound)throw new InvalidDataException();var bytes=new byte[checked((int)fs.Length)];fs.ReadExactly(bytes);
        if(fs.ReadByte()!=-1||bytes.Contains((byte)0))throw new InvalidDataException();
        return Utf8.GetString(bytes);
    }
    static void CheckHandle(SafeFileHandle h,string path){
        if(OperatingSystem.IsWindows()){
            if(!GetFileInformationByHandle(h,out var i)||i.Nlinks!=1 || (i.Attributes&(uint)(FileAttributes.ReparsePoint|FileAttributes.Device|FileAttributes.Directory))!=0 || GetFileType(h)!=1)throw new InvalidDataException();
            var name=new StringBuilder(32768);var len=GetFinalPathNameByHandle(h,name,(uint)name.Capacity,0);
            if(len==0||len>=name.Capacity||!string.Equals(name.ToString(),@"\\?\"+Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
        }else if(OperatingSystem.IsLinux()){
            var buf=Marshal.AllocHGlobal(256);try{if(statx(h.DangerousGetHandle().ToInt32(),"",0x1000,0x7ff,buf)!=0 || Marshal.ReadInt32(buf,16)!=1 || ((ushort)Marshal.ReadInt16(buf,28)&0xf000)!=0x8000)throw new InvalidDataException();}finally{Marshal.FreeHGlobal(buf);}
        }else throw new PlatformNotSupportedException();
    }
    [StructLayout(LayoutKind.Sequential)]struct FileInfoNative{public uint Attributes,CtimeLow,CtimeHigh,AtimeLow,AtimeHigh,MtimeLow,MtimeHigh,Volume,SizeHigh,SizeLow,Nlinks,IndexHigh,IndexLow;}
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool GetFileInformationByHandle(SafeFileHandle h,out FileInfoNative i);
    [DllImport("kernel32.dll")]static extern uint GetFileType(SafeFileHandle h);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern uint GetFinalPathNameByHandle(SafeFileHandle h,StringBuilder name,uint size,uint flags);
    [DllImport("libc",SetLastError=true)]static extern int statx(int fd,string path,int flags,uint mask,IntPtr buffer);

    public async Task<ToolResult> RunAsync(string name,JsonElement args,CancellationToken ct){
        try{
            ct.ThrowIfCancellationRequested();if(args.ValueKind!=JsonValueKind.Object || args.GetRawText().Length>128000 || args.EnumerateObject().Any(x=>x.Value.ValueKind==JsonValueKind.String&&filter.Sensitive(x.Value.GetString()!)))throw new InvalidDataException();
            switch(name){
                case "glob": case "grep": return SearchFiles(name,args,ct);
                case "workspace_list_files":{
                    Fields(args,"path");string dir=Resolve(args.TryGetProperty("path",out var p)?p.GetString()??"":"",true);var list=new List<string>();var queue=new Queue<string>();queue.Enqueue(dir);var scanned=0;
                    while(queue.Count>0 && scanned<5000 && list.Count<100){var current=queue.Dequeue();var within=Path.GetRelativePath(root,current);Resolve(within,true);foreach(var file in Directory.EnumerateFileSystemEntries(current)){ct.ThrowIfCancellationRequested();if(++scanned>5000||list.Count>=100)break;var rel=Path.GetRelativePath(root,file);try{var entry=Resolve(rel);if(Directory.Exists(entry)){if(Path.GetFileName(entry) is not ("node_modules" or "obj" or "bin" or "build" or "dist"))queue.Enqueue(entry);}else list.Add(rel.Replace('\\','/'));}catch(IOException){}catch(InvalidDataException){}catch(UnauthorizedAccessException){}}}
                    return new((list.Count==0?"No files":string.Join('\n',list))+(scanned>=5000||list.Count>=100?"\n[scan limit]":""));
                }
                case "file_read":{
                    Fields(args,"path","offset","limit","cursor");var cursor=args.TryGetProperty("cursor",out var cur)&&cur.ValueKind!=JsonValueKind.Null?Prop(args,"cursor"):null;
                    var path=Resolve(Prop(args,"path"));return Page(path,Read(path),Number(args,"offset",0,0,10000000),Math.Min(200,Number(args,"limit",200,1,2000)),cursor);
                }
                case "file_write": case "str_replace_editor":{
                    bool write=name=="file_write";if(write) Fields(args,"path","content","append","overwrite");else Fields(args,"path","command","old_str","new_str");
                    var rel=Prop(args,"path");var path=Resolve(rel);string? before=File.Exists(path)?Read(path):null;
                    if(before!=null && !observed.ContainsKey(path))return new("Сначала прочитайте существующий файл инструментом file_read, затем предложите изменение.",true);
                    if(observed.TryGetValue(path,out var known) && known!=before)return new("Файл изменился. Прочитайте его ещё раз.",true);
                    var old=before??"";
                    var crlf=old.Contains("\r\n")&&!old.Replace("\r\n","").Contains('\n');
                    string Eol(string value)=>crlf?value.ReplaceLineEndings("\r\n"):old.Contains('\n')&&!old.Contains('\r')?value.Replace("\r\n","\n"):value;
                    if(filter.Sensitive(old))throw new InvalidDataException();string next;
                    if(write){next=Eol(Prop(args,"content"));if(Bool(args,"append"))next=old+next;else if(old.Length>0 && next.Length*2<old.Length&&!Bool(args,"overwrite"))return new("Для сокращённой перезаписи нужен overwrite.",true);}
                    else {string from=Eol(Prop(args,"old_str"));if(Prop(args,"command")!="str_replace"||from.Length==0||old.IndexOf(from,StringComparison.Ordinal)<0||old.IndexOf(from,StringComparison.Ordinal)!=old.LastIndexOf(from,StringComparison.Ordinal))return new("Ожидалось ровно одно совпадение.",true);next=old.Replace(from,Eol(Prop(args,"new_str")),StringComparison.Ordinal);}
                    if(Utf8.GetByteCount(next)>64000 ||next.Contains('\0') ||filter.Sensitive(next))throw new InvalidDataException();
                    if(old==next && before!=null)return new("Без изменений.");
                    var summary=Diff(old,next);
                    if(!Directory.Exists(Path.GetDirectoryName(path)))summary="Будут созданы недостающие папки для "+rel+"\n"+summary; // includes every changed line; JSON disambiguates newlines, control characters and trailing spaces.
                    if(!await review("Изменить "+rel,SafeDisplay(summary)+"\n\nПолное новое содержимое (JSON):\n"+JsonSerializer.Serialize(next)).WaitAsync(ct))return new("Пользователь отклонил изменение. Файл не изменён.",true);
                    ct.ThrowIfCancellationRequested();if(Resolve(rel)!=path ||(File.Exists(path)?Read(path):null)!=before)return new("Файл изменился после предпросмотра; запись отменена.",true);
                    var parent=Path.GetDirectoryName(path)!;if(!Directory.Exists(parent)){
                        var cursor=root;
                        foreach(var part in Path.GetRelativePath(root,parent).Split(Path.DirectorySeparatorChar)){
                            ct.ThrowIfCancellationRequested();
                            cursor=Path.Combine(cursor,part);
                            var relative=Path.GetRelativePath(root,cursor);
                            Resolve(relative);
                            Directory.CreateDirectory(cursor);
                            Resolve(relative);
                        }
                    }
                    var temp=Path.Combine(parent,".canterlot-"+Guid.NewGuid().ToString("N")+".tmp");
                    try{using(var h=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){h.Write(Utf8.GetBytes(next));h.Flush(true);}
                        ct.ThrowIfCancellationRequested();if(Resolve(rel)!=path ||(File.Exists(path)?Read(path):null)!=before)return new("Файл изменился до применения; запись отменена.",true);
                        File.Move(temp,path,overwrite:before!=null);observed[path]=next;nextPage.Remove(path);
                    }finally{if(File.Exists(temp))File.Delete(temp);}
                    return new("Сохранено: "+rel,Snapshot:next);
                }
                case "bash":{
                    Fields(args,"command","description","run_in_background");if(Bool(args,"run_in_background"))throw new InvalidDataException();
                    var cmd=Prop(args,"command");if(cmd.Length is 0 or >8000||cmd.Any(char.IsControl))throw new InvalidDataException();
                    if(!await review("Запустить локальную команду?",root+"\n\n"+cmd+"\n\nКоманда работает с правами вашего пользователя. Это не песочница. Отдельно запущенные процессы могут пережить Stop.").WaitAsync(ct))return new("Пользователь отказался. Команда не запускалась. Не повторяйте её или варианты. Если проверка недоступна, укажите это в отчёте.",true);
                    // Even a command that fails or times out may have changed the workspace.
                    observed.Clear();nextPage.Clear();
                    return await Shell(root,cmd,ct);
                }
                case "web_search" when search!=null:
                    try{return new(await search.RunAsync(args,review,ct));}
                    catch(InvalidOperationException ex){return new(filter.Clean(ex.Message),true); }
                case "web_search": case "fetch_web_page":if(name=="fetch_web_page"&&filter.Sensitive(Uri.UnescapeDataString(Prop(args,"url"))))throw new InvalidDataException();return new(Clip(await StudioWeb.RunAsync(name,args,review,ct)));
                default:throw new InvalidDataException();
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(FileNotFoundException){return new("Файл не найден. Проверьте путь через glob. Для нового файла используйте write.",true);}
        catch(DirectoryNotFoundException){return new("Папка не найдена. Проверьте путь через glob. При записи write создаст недостающие папки.",true);}
        catch(Exception ex) when(ex is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception or InvalidDataException or OperationCanceledException){return new("Операция не завершена. Проверьте путь, формат или разрешение.",true);}
    }
    static string Diff(string a,string b){var left=a.Split('\n');var right=b.Split('\n');int i=0,end=0;while(i<Math.Min(left.Length,right.Length)&&left[i]==right[i])i++;while(end<Math.Min(left.Length,right.Length)-i&&left[^(end+1)]==right[^(end+1)])end++;return $"@@ строка {i+1} @@\n"+string.Join('\n',left.Skip(i).Take(left.Length-i-end).Select(x=>"- "+x).Concat(right.Skip(i).Take(right.Length-i-end).Select(x=>"+ "+x)));}
    static string Clip(string t)=>t.Length<=12000?t:t[..6000]+"\n[вывод сокращён]\n"+t[^5800..];
    static async Task<ToolResult> Shell(string dir,string cmd,CancellationToken token){
        token.ThrowIfCancellationRequested();
        var ps=new ProcessStartInfo{FileName=OperatingSystem.IsWindows()?Path.Combine(Environment.SystemDirectory,"cmd.exe"):"/bin/sh",WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};StudioHost.SafeEnvironment(ps,true);
        if(OperatingSystem.IsWindows())ps.Arguments="/d /s /c \""+cmd+"\"";else {ps.ArgumentList.Add("-c");ps.ArgumentList.Add(cmd);}
        using var proc=new Process{StartInfo=ps};using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(60));proc.Start();proc.StandardInput.Close();
        using var interrupt=deadline.Token.Register(()=>StudioHost.Kill(proc));var consumed=0;
        async Task<string> Drain(StreamReader r){var b=new char[4096];var text=new StringBuilder();while(true){int n=await r.ReadAsync(b,deadline.Token);if(n==0)break;if(Interlocked.Add(ref consumed,n)>1000000){deadline.Cancel();break;}if(text.Length<12000)text.Append(b,0,Math.Min(12000-text.Length,n));}return text.ToString();}
        try{var stdout=Drain(proc.StandardOutput);var stderr=Drain(proc.StandardError);await Task.WhenAll(stdout,stderr,proc.WaitForExitAsync(deadline.Token));deadline.Token.ThrowIfCancellationRequested();return new(Clip($"exit {proc.ExitCode}\n"+stdout.Result+"\n"+stderr.Result),proc.ExitCode!=0,true);}
        catch(Exception) when(deadline.IsCancellationRequested){token.ThrowIfCancellationRequested();return new("Команда запущена, но остановлена по лимиту времени или вывода.",true,true);}finally{StudioHost.Kill(proc);}
    }
}
