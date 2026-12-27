using Canterlot.Studio;
using static Fixture;

static class QaCommandCase
{
    // One selected QA pony, a real shell but a harmless platform-neutral command: verify
    // both denial and successful invocation. Never run model-supplied fixture parameters.
    public static async Task Run(Fixture f,CancellationToken ct)
    {
        const string qa="fluttershy",denied="echo DECLINED-QA-043",approved="echo APPROVED-QA-043";
        var reviews=new List<string>();int requested=0;bool sawOutput=false,sawDenied=false;
        f.Reply=w=>{
            if(!Messages(w,"system").Contains("Your team member ID: "+qa))return Text("No auxiliary work.");
            var toolText=Messages(w,"tool");var tools=Tools(w);
            if(requested==0){Check(tools.Contains("bash")&&!tools.Overlaps(["write","edit","file_write","str_replace_editor"]),"QA did not receive shell-only mutating capability");requested++;return f.Tool("bash",new{command=denied});}
            if(requested==1){sawDenied=toolText.Contains("отказался");requested++;return f.Tool("bash",new{command=approved});}
            sawOutput=toolText.Contains("exit 0")&&toolText.Contains("APPROVED-QA-043")&&!toolText.Contains("DECLINED-QA-043");
            return Text("QA command complete.");
        };
        var result=await TeamOrchestrator.RunAsync([qa],"Run a local test command and summarize its result.",async(c,t)=>
            await f.Host.RunAsync(f.Workspace,f.Endpoint,f.Model,null,c.MemberId,c.Prompt,[],
                (title,details)=>{Check(title.Contains("команду"),"Unexpected review type");if(details.Contains(denied)){reviews.Add(denied);return Task.FromResult(false);}
                   if(details.Contains(approved)){reviews.Add(approved);return Task.FromResult(true);}throw new IOException("Unexpected command, not approved by test.");},
                (_,_)=>{},t,c.Stage,team:c.Context),_=>{},ct);
        if(f.ServerFault!=null)throw f.ServerFault;
        Check(!result.Complete&&reviews.SequenceEqual([denied,approved])&&sawDenied&&sawOutput&&result.Text.Contains("сохранений файлов: 0; запущено команд: 1"),
            $"QA command evidence wrong: {result.Complete} / approvals {reviews.Count} / saw denial {sawDenied} / observed output {sawOutput} / {result.Text}");
        Console.WriteLine("PASS one QA member: no direct edit tool; declined command never started, second approved command reached real shell and returned exit status; journal counted exactly one launch.");
    }
}
