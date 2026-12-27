using System.Text.Json;
using static Fixture;

static class RepeatCase
{
    public static async Task Run(Fixture f,CancellationToken ct)
    {
        const string filename="team-fixture.txt", original="violet-castle-043";
        File.WriteAllText(Path.Combine(f.Workspace,filename),original);
        int start=f.Requests, requested=0, dispatched=0; bool refused=false;
        f.Reply=w=>{
            var toolText=Messages(w,"tool");
            if(toolText.Contains(original) && w.GetProperty("messages").EnumerateArray()
                .Where(m=>m.GetProperty("role").GetString()=="tool").Any(m=>{
                    var s=m.GetProperty("content").ToString();
                    return s.Length>0&&!s.Contains(original)&&!s.Contains("[cached",StringComparison.OrdinalIgnoreCase)
                        &&(s.Contains("повтор",StringComparison.OrdinalIgnoreCase)||s.Contains("прочитал",StringComparison.OrdinalIgnoreCase)
                            ||s.Contains("уже",StringComparison.OrdinalIgnoreCase)||s.Contains("Refus",StringComparison.OrdinalIgnoreCase)
                            ||s.Contains("already",StringComparison.OrdinalIgnoreCase));
                })){refused=true;return Text("REPETITION_BLOCKED");}
            Check(requested++<12,"Repeated reads were not bounded.");return f.Tool("read",new{file_path=filename});
        };
        var answer=await f.Host.RunAsync(f.Workspace,f.Endpoint,f.Model,null,"princess-luna","Inspect team-fixture.txt and describe it.",[],
            (_,_)=>throw new IOException("Unexpected mutation/command review."),(kind,value)=>{if(kind=="tool"&&value=="file_read")dispatched++;},ct,"review");
        if(f.ServerFault!=null)throw f.ServerFault;
        Check(refused&&answer.Contains("REPETITION_BLOCKED")&&dispatched is >0 and <=3&&requested>dispatched&&f.Requests-start<=12,
            $"Loop guard not proven: repeated attempts={requested}, desktop reads={dispatched}, wire={f.Requests-start}, refusal={refused}, final={answer}.");
        Console.WriteLine($"PASS pinned Conexy repeated-tool guard, unchanged file: {requested} read attempts, {dispatched} reached disk, remaining refused before dispatch; {f.Requests-start} loopback requests.");
    }
}
