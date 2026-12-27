using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Canterlot.Studio;
static string Json(object o)=>JsonSerializer.Serialize(o);
static void Emit(object packet)=>Console.WriteLine(Json(packet));
static JsonElement J(object value)=>JsonSerializer.SerializeToElement(value);
if(args.Length>0 && args[0]=="child"){
    Emit(new{type="hello",protocol=1,engine="ConexyAgentRunner",upstream=StudioHost.CoreRevision});
    var start=JsonDocument.Parse(Console.ReadLine()!).RootElement;
    if(start.GetProperty("model").GetString()!="mock"||start.GetProperty("personaId").GetString()!="rainbow-dash"||start.GetProperty("key").GetString()!="sentinel-secret-value"||start.GetProperty("history").GetArrayLength()!=2||Environment.GetEnvironmentVariable("CANTERLOT_FORBIDDEN_TEST")!=null)return 9;
    if(args[1]=="stop"){await Task.Delay(Timeout.Infinite);return 1;}
    Emit(new{type="status",text="Работаю"});Emit(new{type="delta",text="<th"});Emit(new{type="delta",text="ink>private</think>hello\n"});
    const string id="8f27682ffb1b42b398578202b88a37ea";
    if(args[1] is "approve" or "reject" or "partial"){
        const string readId="f304be65751642e59852443ecb2f674f";
        Emit(new{type="tool",id=readId,name="file_read",args=new{path="demo.txt"}});
        var read=JsonDocument.Parse(Console.ReadLine()!).RootElement;
        if(read.GetProperty("id").GetString()!=readId || read.GetProperty("error").GetBoolean())return 12;
    }
    Emit(new{type="tool",id,name="file_write",args=new{path="demo.txt",content="changed"}});
    var r=JsonDocument.Parse(Console.ReadLine()!).RootElement;
    if(r.GetProperty("id").GetString()!=id||r.GetProperty("error").GetBoolean()!=(args[1] is not ("approve" or "partial")))return 11;
    if(args[1]=="partial"){Emit(new{type="error",text="private failure"});return 2;}
    if(args[1]=="reject"){
        Emit(new{type="tool",id=Guid.NewGuid().ToString("N"),name="file_write",args=new{path="demo.txt",content="changed"}});
        if(!JsonDocument.Parse(Console.ReadLine()!).RootElement.GetProperty("error").GetBoolean())return 13;
    }
    Emit(new{type="done",status="completed",text="<think>hidden</think>Hello sentinel-secret-value"});return 0;
}
var root=Directory.CreateTempSubdirectory("canterlot-cs-tests-").FullName;int count=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);count++;}
VerificationCases.Run(Check);
var data=new VisibleText("sentinel-secret-value");string stream="";var vs=new VisibleStream(data,s=>stream+=s);vs.Append("public\n<th");vs.Append("ink>private\nline</think>safe\n");vs.Append("sentinel-se");vs.Append("cret-value\n");vs.Append("-----BEGIN TEST PRIVATE KEY-----\nsecret-line\n-----END TEST PRIVATE KEY-----\n");vs.Finish();
Check(stream=="public\nsafe\n[redacted]\n","public text filter removes split tags, secret and multiline private material");
bool permit=false;var reviews=0;string detail="";
var tools=new WorkspaceTools(root,data,(t,b)=>{reviews++;detail=b;return Task.FromResult(permit);});
try{
  Task<ToolResult> Run(string name,object a)=>tools.RunAsync(name,J(a),CancellationToken.None);
  var path=Path.Combine(root,"demo.txt");
  await File.WriteAllTextAsync(path,"old");Check(!(await Run("file_read",new{path="demo.txt"})).Error,"scoped read");
  var r=await Run("str_replace_editor",new{path="demo.txt",command="str_replace",old_str="old",new_str="new"});
  Check(r.Error&&File.ReadAllText(path)=="old"&&reviews==1&&detail.Contains("- old")&&detail.Contains("+ new"),"rejected diff makes no change");
  permit=true;r=await Run("str_replace_editor",new{path="demo.txt",command="str_replace",old_str="old",new_str="new"});Check(!r.Error&&File.ReadAllText(path)=="new","accepted exact patch");
  await File.WriteAllTextAsync(path,"external edit");
  r=await Run("file_write",new{path="demo.txt",content="overwrite",overwrite=true});Check(r.Error&&File.ReadAllText(path)=="external edit","stale base refused before review");
  await Run("file_read",new{path="demo.txt"});
  int conflictReviews=0;
  var conflict=new WorkspaceTools(root,data,(_,_)=>{conflictReviews++;File.WriteAllText(path,"during review");return Task.FromResult(true);});
  r=await conflict.RunAsync("file_write",J(new{path="demo.txt",content="blind",overwrite=true}),default);Check(r.Error&&conflictReviews==0&&File.ReadAllText(path)=="external edit","new agent cannot blindly overwrite existing file");
  await conflict.RunAsync("file_read",J(new{path="demo.txt"}),default);r=await conflict.RunAsync("file_write",J(new{path="demo.txt",content="proposed",overwrite=true}),default);Check(r.Error&&conflictReviews==1&&File.ReadAllText(path)=="during review","post-review stale write refused");
  permit=false;
  r=await Run("file_write",new{path="nested/sub/example.cs",content="alpha\r\n\tbeta\r\n"});
  Check(r.Error&&!Directory.Exists(Path.Combine(root,"nested")),"rejected write creates no folders");
  permit=true;
  r=await Run("file_write",new{path="nested/sub/example.cs",content="alpha\r\n\tbeta\r\n"});
  Check(!r.Error&&r.Snapshot!=null,"approved write creates nested directories with audit snapshot");
  r=await Run("str_replace_editor",new{path="nested/sub/example.cs",command="str_replace",old_str="alpha\n\tbeta",new_str="first\n\tsecond"});
  Check(!r.Error&&File.ReadAllText(Path.Combine(root,"nested/sub/example.cs"))=="first\r\n\tsecond\r\n","patch preserves CRLF and tabs");
  r=await Run("glob",new{pattern="nested/**/*.cs"});
  Check(r.Text=="nested/sub/example.cs","glob recursive directory match");
  r=await Run("grep",new{pattern="SECOND",ignore_case=true,glob="*.cs",context_lines=1});
  Check(r.Text.Contains("example.cs:1: first")&&r.Text.Contains("example.cs:2: \tsecond"),"grep context and case");
  r=await Run("grep",new{pattern="first",path=".."});
  Check(r.Error,"grep stays in workspace");
  r=await Run("grep",new{pattern="["});
  Check(r.Error,"invalid pattern fails safely");
  foreach(var name in new[]{"../outside",".git/config","keys.pem","auth.json","AUX.txt","x:b"}){var previous=reviews;r=await Run("file_write",new{path=name,content="x"});Check(r.Error&&reviews==previous,"restricted path: "+name);}
  await File.WriteAllTextAsync(Path.Combine(root,"a.txt"),"alpha\nbeta\ngamma");
  r=await Run("file_read",new{path="a.txt",offset=1,limit=1});Check(!r.Error&&r.Text.Contains("2: beta")&&!r.Text.Contains("gamma"),"bounded page");
  static string? Next(ToolResult page){const string mark="; дальше: cursor=\"";int start=page.Text.LastIndexOf(mark,StringComparison.Ordinal);if(start<0)return null;start+=mark.Length;return page.Text[start..page.Text.IndexOf('"',start)];}
  await File.WriteAllTextAsync(Path.Combine(root,"pages.txt"),"one\ntwo\nthree\nfour\nfive");
  string? nextPage=null;int row=0;
  foreach(string expected in new[]{"one","two","three","four","five"}){
      r=await Run("file_read",new{path="pages.txt",limit=1,cursor=nextPage});row++;
      Check(!r.Error && r.Text.Contains(row+": "+expected+"\n") && ((nextPage=Next(r))!=null)==(row<5),"legitimate page "+row);
  }
  r=await Run("file_read",new{path="pages.txt",limit=1,cursor="4"});Check(r.Error,"replayed cursor refused");
  nextPage=Next(await Run("file_read",new{path="pages.txt",limit=1}));
  await File.AppendAllTextAsync(Path.Combine(root,"pages.txt"),"!");
  r=await Run("file_read",new{path="pages.txt",limit=1,cursor=nextPage});Check(r.Error,"stale cursor refused after external change");
  r=await Run("file_read",new{path="pages.txt",limit=1});Check(!r.Error && Next(r)!=null,"fresh version may restart at offset zero");
  r=await Run("file_read",new{path="demo.txt",limit=1,cursor=Next(r)});Check(r.Error,"unissued cursor refused for another path");
  await File.WriteAllTextAsync(Path.Combine(root,"long.txt"),new string('x',6581)+"🐎"+new string('y',800));
  r=await Run("file_read",new{path="long.txt"});nextPage=Next(r);
  var secondPage=await Run("file_read",new{path="long.txt",cursor=nextPage});
  Check(!r.Error && nextPage!=null && !secondPage.Error && !r.Text.Contains('�') && secondPage.Text.Contains("🐎"),"long line resumes without splitting surrogate");
  r=await Run("workspace_list_files",new{});Check(!r.Error&&r.Text.Contains("a.txt")&&r.Text.Contains("demo.txt"),"workspace list");
  if(!OperatingSystem.IsWindows()){File.CreateSymbolicLink(Path.Combine(root,"link"),path);r=await Run("file_read",new{path="link"});Check(r.Error,"symlink refused");}
  r=await Run("file_write",new{path="new.txt",content="sentinel-secret-value"});Check(r.Error&&!File.Exists(Path.Combine(root,"new.txt")),"key not written");
  permit=false;r=await Run("bash",new{command="echo safe"});Check(r.Error&&!r.Executed,"unapproved command not started");
  permit=true;r=await Run("bash",new{command="echo safe"});Check(!r.Error&&r.Executed&&r.Text.Contains("safe"),"approved local shell, bounded streams");
  int beforeShellWrite=reviews;r=await Run("file_write",new{path="a.txt",content="changed",overwrite=true});Check(r.Error&&reviews==beforeShellWrite,"executed shell invalidates prior read observations");
  // Exercise the real transport/protocol with a deterministic child, independently of optional network/upstream.
  Environment.SetEnvironmentVariable("CANTERLOT_FORBIDDEN_TEST","do not forward");
  // Framework-dependent test apphost needs its private dotnet location; use absolute dotnet + dll instead.
  var hostPath=Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");if(string.IsNullOrEmpty(hostPath)){var u=System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory();hostPath=Path.GetFullPath(Path.Combine(u,"..","..","..",OperatingSystem.IsWindows()?"dotnet.exe":"dotnet"));}
  StudioHost Child(string what)=>new(()=>{var p=new ProcessStartInfo(hostPath);p.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);p.ArgumentList.Add("child");p.ArgumentList.Add(what);return p;});
  var h=new[]{("user","first"),("assistant","last")};
  foreach(var (scenario,stage) in new[]{("approve","single"),("reject","single"),("policy","plan"),("policy","review"),("policy","chat")}){
      File.WriteAllText(path,"old");int seen=0;string visible="";
      var result=await Child(scenario).RunAsync(root,"http://127.0.0.1:1234/v1","mock","sentinel-secret-value","0","test",h,(t,b)=>{seen++;return Task.FromResult(scenario!="reject");},(k,v)=>{if(k=="delta")visible+=v;},default,stage);
      Check(result=="Hello [redacted]"&&visible=="hello\n"&&seen==(scenario=="policy"?0:1)&&File.ReadAllText(path)==(scenario=="approve"?"changed":"old"),"end-to-end transport: "+scenario+"/"+stage);
  }
  File.WriteAllText(path,"old");bool partialEvent=false;
  var partial=await Child("partial").RunAsync(root,"http://localhost/v1","mock","sentinel-secret-value","0","test",h,(_,_)=>Task.FromResult(true),(k,v)=>partialEvent|=k=="partial",default);
  Check(partialEvent&&partial.Contains("Неполный результат")&&!partial.Contains("private failure")&&File.ReadAllText(path)=="changed","partial save retained and failure redacted");
  var schedule=new List<TeamStep>();
  var adaptive=await TeamOrchestrator.RunAsync(["princess-celestia","rainbow-dash","fluttershy"],"Implement the requested change",(call,_)=>{
    if(call.Phase=="plan")return Task.FromResult(Json(new{kind="edit",requirements=new[]{new{quote="Implement the requested change",check="Changed file and passing project tests"}}}));
    if(call.Stage=="implement")call.Context.Record("file_write",J(new{path="demo.txt"}),"Сохранено: demo.txt",false,false);
    if(call.Stage=="implement")call.Context.Record("bash",J(new{command="node --test"}),"exit 0\n# tests 1\n# suites 0\n# pass 1\n# fail 0\n# cancelled 0\n# skipped 0\n# todo 0\n",false,true);
    return Task.FromResult("done");
  },schedule.Add,default);
  Check(adaptive.Complete&&adaptive.Calls==4&&schedule.Any(s=>s.Status=="completed"&&s.MemberId=="fluttershy"),"selected QA gets independent edge-check turn");
  using(var c=new CancellationTokenSource(350)){try{await Child("stop").RunAsync(root,"http://localhost/v1","mock","sentinel-secret-value","0","test",h,(_,_)=>Task.FromResult(false),(_,_)=>{},c.Token);throw new Exception("Stop did not cancel");}catch(OperationCanceledException){Check(c.IsCancellationRequested,"Stop breaks blocked host");}}
  Console.WriteLine($"{count} checks passed.");return 0;
}finally{Directory.Delete(root,true);}
