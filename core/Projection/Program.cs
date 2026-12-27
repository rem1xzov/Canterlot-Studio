using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Project *Git objects*, not a mutable working tree. Direct child process, never a shell.
internal static class Program
{
    const string Pin = "ad30a756dcbf4645275d90815432a26a42fbe92b";
    const string Repo = "https://github.com/rem1xzov/ConexyAI.git";
    static readonly UTF8Encoding Utf8 = new(false, true);
    static readonly string[] DesktopGuards = ["ConexyAI.Desktop/Tools/ReadLoopGuard.cs","ConexyAI.Desktop/Tools/WriteChurnGuard.cs","ConexyAI.Desktop/Tools/ToolArgs.cs"];
    static readonly Dictionary<string,(string Before, string After)[]> Edits = new(StringComparer.Ordinal)
    {
        ["ConexyAI/ConexyAI.csproj"] = [("<TargetFramework>", "<OutputType>Library</OutputType>\n        <IsPublishable>false</IsPublishable>\n        <TargetFramework>")],
        ["ConexyAI/Service/ConexyAgentRunner.cs"] = [("    internal bool IsToolAllowed(string tool) =>",
            "    // The local host is a further restriction, never a grant outside the upstream profile.\n    public string? LocalWorkerGuidance { get; init; }\n    public bool LocalWorkerMayWrite { get; init; }\n    public Func<string, bool>? LocalCapability { get; init; }\n    public Func<LlmToolCall, CancellationToken, Task<ConexyToolResult>>? LocalDispatch { get; init; }\n    internal bool IsToolAllowed(string tool) =>\n        LocalCapability != null && tool != Expand && !LocalCapability(tool) ? false :"),
            // Preserve model-report provenance separately from the original runner's synthetic final notes.
            ("    public TurnResult? LastOutcome { get; private set; }","    public bool LocalHasFinalReport { get; private set; }\n    public TurnResult? LastOutcome { get; private set; }"),
            ("        LastOutcome = null;", "        LocalHasFinalReport = false;\n        LastOutcome = null;"),
            ("                var finalAnswer = AppendNote(answer, JoinNotes(turnNotes));", "                LocalHasFinalReport = !string.IsNullOrWhiteSpace(finalText) && llmTurn.FinishReason is (\"stop\" or \"end_turn\" or null);\n                var finalAnswer = AppendNote(answer, JoinNotes(turnNotes));"),
            // Prefetch was ordered before batch de-dup and loop checks upstream. Local side effects must stay behind both.
            ("if (pages.Count < 2)", "if (LocalDispatch is not null || pages.Count < 2)"),
            ("if (reads.Count < 2)", "if (LocalDispatch is not null || reads.Count < 2)")],
        ["ConexyAI/Service/ConexyAgentRunner.Worker.cs"] = [("new(\"system\", system),", "new(\"system\", LocalWorkerGuidance ?? system),"),
            // A local worker has its own accurate desktop ToolGuide; do not also inject server-only sandbox/background instructions.
            ("if (AgentToolCatalog.GuidanceFor(AdvertisedToolNames(_tools))", "if (LocalWorkerGuidance is null && AgentToolCatalog.GuidanceFor(AdvertisedToolNames(_tools))"),
            ("if (_tools.Count > 0 && !noWorkNudged", "if ((LocalWorkerGuidance is null || LocalWorkerMayWrite) && _tools.Count > 0 && !noWorkNudged"),
            ("answer.Append(ExtractTextContent(turn.Message));","if (LocalWorkerGuidance is not null && (string.IsNullOrWhiteSpace(ExtractTextContent(turn.Message)) || turn.FinishReason is not (\"stop\" or null or \"end_turn\") || (workerFiles.Count==0 && ClaimsEdits(ExtractTextContent(turn.Message))))) throw new System.IO.InvalidDataException(\"Local worker result was incomplete.\");\n                answer.Append(ExtractTextContent(turn.Message));")],
        ["ConexyAI/Service/ConexyAgentRunner.Dispatch.cs"] = [("            var root = doc.RootElement;",
            "            var root = doc.RootElement;\n            if (LocalDispatch is not null && toolCall.Function.Name != \"todo_write\")\n            {\n                if (!IsToolAllowed(toolCall.Function.Name) || LocalCapability?.Invoke(toolCall.Function.Name) != true)\n                    return new(toolCall.Id, \"Tool not enabled in the local client.\", true);\n                return await LocalDispatch(toolCall, ct);\n            }")]
    };
    static async Task<byte[]> Git(string checkout, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { UseShellExecute=false, RedirectStandardOutput=true, WorkingDirectory=checkout };
        // Ignore local "replace" refs that could otherwise return content other than the pin.
        psi.ArgumentList.Add("--no-replace-objects");
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var p = Process.Start(psi) ?? throw new IOException("Cannot run git.");
        using var ms = new MemoryStream();
        await p.StandardOutput.BaseStream.CopyToAsync(ms);
        await p.WaitForExitAsync();
        if (p.ExitCode!=0) throw new IOException($"git {args[0]} failed ({p.ExitCode}).");
        return ms.ToArray();
    }
    static void Check(bool ok, string error) { if (!ok) throw new InvalidDataException(error); }
    static async Task Main(string[] args)
    {
        if(args.Length<2 || !new[]{"fetch","prepare","verify"}.Contains(args[0])) throw new ArgumentException("fetch <new checkout> | prepare|verify <checkout> <projection>");
        var checkout = Path.GetFullPath(args[1]);
        if (args[0]=="fetch") {
            Check(args.Length==2 && !Directory.Exists(checkout) && !File.Exists(checkout), "Fetch requires a new checkout directory.");
            Directory.CreateDirectory(checkout);
            await Git(checkout, "init","-q");
            await Git(checkout, "fetch","--no-tags","--depth=1",Repo,Pin);
            await Git(checkout, "checkout","-q","--detach","FETCH_HEAD");
        }
        Check(Utf8.GetString(await Git(checkout,"rev-parse","HEAD")).Trim()==Pin,"Incorrect ConexyAI revision.");
        if(args[0]=="fetch"){Console.WriteLine("Fetched "+Pin);return;}
        Check(args.Length==3,"Projection directory required.");
        var output=Path.GetFullPath(args[2]);
        var write=args[0]=="prepare";
        if(write) Check(!Directory.Exists(output)&&!File.Exists(output),"Projection path already exists; choose an empty destination or use verify.");
        var parent=Path.GetDirectoryName(output) ?? throw new IOException("Invalid output path.");
        Directory.CreateDirectory(parent);
        var stage=write?Path.Combine(parent,".conexy-stage-"+Guid.NewGuid().ToString("N")):output;
        if(write) Directory.CreateDirectory(stage);
        var expected=new HashSet<string>(StringComparer.OrdinalIgnoreCase){".source-revision"};
        int adapted=0;
        try {
            var tree=Utf8.GetString(await Git(checkout,["ls-tree","-r","-z",Pin,"--","ConexyAI","ConexyAI.Shared",..DesktopGuards]));
            foreach(var entry in tree.Split('\0',StringSplitOptions.RemoveEmptyEntries)) {
                var tab=entry.IndexOf('\t'); Check(tab>0,"Invalid git tree entry.");
                var rel=entry[(tab+1)..];
                if(!(rel.EndsWith(".cs",StringComparison.Ordinal) || rel.EndsWith(".csproj",StringComparison.Ordinal)) || rel=="ConexyAI/Program.cs") continue;
                var meta=entry[..tab].Split(' ');
                Check(meta.Length==3 && meta[0]=="100644" && meta[1]=="blob" && Regex.IsMatch(meta[2],"^[0-9a-f]{40}$"),"Unexpected Git metadata");
                Check(!Path.IsPathRooted(rel) && !rel.Contains('\\') && !rel.Contains(':') && rel.Split('/').All(t=>t.Length>0 && t!="." && t!="..")&&expected.Add(rel),"Unexpected projection path.");
                var bytes=await Git(checkout,"cat-file","blob",meta[2]);
                if(Edits.TryGetValue(rel,out var fileEdits)){
                    var s=Utf8.GetString(bytes);
                    foreach(var e in fileEdits){
                        Check(s.IndexOf(e.Before,StringComparison.Ordinal)>=0 && s.IndexOf(e.Before,StringComparison.Ordinal)==s.LastIndexOf(e.Before,StringComparison.Ordinal),"Non-unique projection adaptation anchor: "+rel);
                        s=s.Replace(e.Before,e.After,StringComparison.Ordinal);
                    }
                    bytes=Utf8.GetBytes(s); adapted++;
                }
                var path=Path.Combine(stage,rel);
                if(write) {Directory.CreateDirectory(Path.GetDirectoryName(path)!); await File.WriteAllBytesAsync(path,bytes);}
                else Check(File.Exists(path) && bytes.AsSpan().SequenceEqual(File.ReadAllBytes(path)), "Changed or missing source: "+rel);
            }
            Check(expected.Count-1==505 && adapted==4 && DesktopGuards.All(expected.Contains),"Pinned source inventory mismatch.");
            var revision=Path.Combine(stage,".source-revision");
            if(write) {await File.WriteAllTextAsync(revision,Pin+"\n",Utf8); Directory.Move(stage,output);}
            else {
                Check(File.ReadAllText(revision).Trim()==Pin,"Projection revision mismatch.");
                foreach(var f in Directory.EnumerateFiles(stage,"*",SearchOption.AllDirectories)) {
                    var path=Path.GetRelativePath(stage,f).Replace('\\','/');
                    if(path.Split('/').Any(s=>s=="obj"||s=="bin"))continue;
                    Check(expected.Contains(path),"Unexpected projected file: "+path);
                }
            }
            Console.WriteLine($"{args[0]}: {Pin}; 505 source files; 501 exact, 4 adapted.");
        } finally {if(write && Directory.Exists(stage))Directory.Delete(stage,true);}
    }
}
