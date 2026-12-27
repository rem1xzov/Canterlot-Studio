using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Canterlot.Studio;
internal sealed partial class WorkspaceTools
{
    static Regex GlobPattern(string value)
    {
        if(value.Length is 0 or >256)throw new ArgumentException();
        string pattern=Regex.Escape(value.Replace('\\','/'))
            .Replace(@"\*\*/","(?:.*/)?").Replace(@"\*\*",".*")
            .Replace(@"\*","[^/]*").Replace(@"\?","[^/]");
        if(!pattern.Contains('/')||!value.Replace('\\','/').Contains('/'))pattern="(?:.*/)?"+pattern;
        return new Regex("^"+pattern+"$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    }

    ToolResult SearchFiles(string tool,JsonElement args,CancellationToken ct)
    {
        bool grep=tool=="grep";
        Fields(args,"pattern","path","max_results","glob","ignore_case","context_lines","output_mode","include_ignored");
        var pattern=Prop(args,"pattern");
        if(pattern.Length is 0 or >512)return new("Use a pattern of 1–512 characters.",true);
        var dir=Resolve(args.TryGetProperty("path",out _)?Prop(args,"path"):"",true);
        var limit=Number(args,"max_results",grep?80:200,1,grep?400:2000);
        var context=Number(args,"context_lines",0,0,10);
        var mode=args.TryGetProperty("output_mode",out _)?Prop(args,"output_mode"):"content";
        if(mode is not ("files" or "count" or "content"))return new("Expected files, count or content.",true);
        try{
            var match=grep?new Regex(pattern,RegexOptions.CultureInvariant|(Bool(args,"ignore_case")?RegexOptions.IgnoreCase:0),TimeSpan.FromMilliseconds(30)):null;
            var glob=GlobPattern(!grep?pattern:args.TryGetProperty("glob",out _)?Prop(args,"glob"):"**");
            var clock=Stopwatch.StartNew();
            var todo=new Queue<string>();todo.Enqueue(dir);
            var results=new List<string>();
            int scanned=0,chars=0;
            bool truncated=false;
            bool Full()=>results.Count>=limit||chars>=20000||clock.ElapsedMilliseconds>3500;
            void Add(string s){results.Add(s);chars+=s.Length;}
            while(todo.TryDequeue(out var current)){
                if(Full()||scanned>=5000){truncated=true;break;}
                Resolve(Path.GetRelativePath(root,current),true);
                foreach(var file in Directory.EnumerateFileSystemEntries(current)){
                    ct.ThrowIfCancellationRequested();
                    if(Full()||++scanned>5000){truncated=true;break;}
                    var rel=Path.GetRelativePath(root,file).Replace('\\','/');
                    try{
                        var path=Resolve(rel);
                        if(Directory.Exists(path)){
                            if(Path.GetFileName(path) is not ("node_modules" or "obj" or "build" or "dist" or "vendor"))todo.Enqueue(path);
                            continue;
                        }
                        if(!glob.IsMatch(rel)||filter.Sensitive(rel))continue;
                        if(match==null){Add(rel);continue;}
                        var body=Read(path);
                        if(filter.Sensitive(body))continue;
                        var lines=body.ReplaceLineEndings("\n").Split('\n');
                        int hits=0,last=-1;
                        for(int i=0;i<lines.Length;i++){
                            if(Full()){truncated=true;break;}
                            if(!match.IsMatch(lines[i]))continue;
                            hits++;
                            if(mode=="files"){Add(rel);break;}
                            if(mode=="count")continue;
                            for(int j=Math.Max(last+1,i-context);j<=Math.Min(lines.Length-1,i+context);j++){
                                if(Full()){truncated=true;break;}
                                Add($"{rel}:{j+1}: {lines[j][..Math.Min(500,lines[j].Length)]}");
                                last=j;
                            }
                        }
                        if(hits>0&&mode=="count")Add($"{rel}: {hits}");
                    }catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.DecoderFallbackException){}
                }
            }
            if(!grep)results.Sort(StringComparer.Ordinal);
            return new((results.Count==0?"No matches":string.Join('\n',results))+(truncated?"\n[scan limit, narrow pattern]":""));
        }catch(Exception e)when(e is RegexMatchTimeoutException or ArgumentException or NotSupportedException){
            return new("Invalid or expensive pattern. Simplify the regex or glob.",true);
        }
    }
}
