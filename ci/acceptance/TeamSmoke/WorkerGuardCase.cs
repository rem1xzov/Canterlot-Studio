using Canterlot.Studio;
using static Fixture;

static class WorkerGuardCase
{
    // Transparent worker RunWorkerAsync, not merely a scheduler mock. Keep asking for one
    // file despite the prior snapshot, until the native guard actually refuses a duplicate.
    public static async Task Run(Fixture f,CancellationToken stop)
    {
        const string lead="princess-celestia",worker="fluttershy",file="worker-read.txt",content="WINGBEAT-043";
        File.WriteAllText(Path.Combine(f.Workspace,file),content);
        int requested=0,dispatched=0;bool gotRef=false,refused=false,leaderSaw=false;TeamCall? call=null;
        f.Reply=w=>{
            var c=call??throw new IOException("Unexpected model request");
            var sys=Messages(w,"system");if(!sys.Contains("Your team member ID: "+c.MemberId))return Text("No auxiliary work.");
            if(c.Phase=="plan")return Text(System.Text.Json.JsonSerializer.Serialize(new{kind="review",requirements=new[]{new{quote="Read the workspace sample",check="Read the sample and report its content"}}}));
            if(c.Phase=="synthesize"){leaderSaw=Messages(w,"user").Contains("WORKER-GUARD-STOP");return Text("PROJECT-CHECK-DONE");}
            var txt=Messages(w,"tool");gotRef|=txt.Contains("снимок",StringComparison.OrdinalIgnoreCase);
            if(gotRef && (txt.Contains("новых данных",StringComparison.OrdinalIgnoreCase)||txt.Contains("без единой правки",StringComparison.OrdinalIgnoreCase))) {
                refused=true;return Text("WORKER-GUARD-STOP");
            }
            Check(requested++<8,"Worker failed to refuse a repeat before budget limit");return f.Tool("read",new{file_path=file});
        };
        var team=await TeamOrchestrator.RunAsync([lead,worker],"Read the workspace sample worker-read.txt and report.",async(c,t)=>{
            call=c;return await f.Host.RunAsync(f.Workspace,f.Endpoint,f.Model,null,c.MemberId,c.Prompt,[],
                (_,_)=>throw new IOException("Unexpected approval in read-only fixture"),(k,v)=>{if(c.MemberId==worker&&k=="tool"&&v=="file_read")dispatched++;},
                t,c.Stage,team:c.Context);
        },_=>{},stop);
        if(f.ServerFault!=null)throw f.ServerFault;
        Check(team.Complete&&refused&&leaderSaw&&dispatched==1&&requested>=3,$"Worker anti-loop not observed: attempts={requested}, desktop reads={dispatched}, snapshot ref={gotRef}, refused={refused}, handoff={leaderSaw}.");
        Console.WriteLine($"PASS actual Conexy worker: {requested} repeated read attempts, one desktop dispatch, context reference then refusal; no extra worker handoff.");
        int workerWire=0,totalReads=0;call=null;var statuses=new List<TeamStep>();
        // Now deliberately ignore *every* refusal. The model never chooses to finish. A
        // fixed cap below the network boundary, not the prompt, must end this worker stage.
        f.Reply=w=>{
            var c=call??throw new IOException("Unexpected model request");
            if(c.Phase=="plan")return Text("Read the fixture.");
            if(c.Phase=="synthesize")return Text("The worker could not finish.");
            Check(++workerWire<=12, "Uncooperative worker exceeded its real HTTP budget");
            return f.Tool("read",new{file_path=file});
        };
        team=await TeamOrchestrator.RunAsync([lead,worker],"Read the workspace sample worker-read.txt and report.",async(c,t)=>{
            call=c;return await f.Host.RunAsync(f.Workspace,f.Endpoint,f.Model,null,c.MemberId,c.Prompt,[],
                (_,_)=>throw new IOException("Unexpected approval in repeat fixture"),(k,v)=>{if(c.MemberId==worker&&k=="tool"&&v=="file_read")totalReads++;},
                t,c.Stage,team:c.Context);
        },statuses.Add,stop);
        if(f.ServerFault!=null)throw f.ServerFault;
        Check(workerWire is >0 and <=12&&totalReads==1&&!team.Complete&&statuses.Any(s=>s.MemberId==worker&&s.Status=="failed"),
            $"Uncooperative worker did not fail closed: calls={workerWire}, disk reads={totalReads}, completed={team.Complete}.");
        Console.WriteLine($"PASS uncooperative worker ignores all read refusals: {workerWire} real HTTP requests maximum, {totalReads} disk read, partial outcome; no recursive delegation.");
    }
}
