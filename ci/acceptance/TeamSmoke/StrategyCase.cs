using Canterlot.Studio;
using static Fixture;

static class StrategyCase
{
    // Use the host and local Review path of the actual desktop app, an inert loopback
    // provider, real foreground failures and a real alternate file read. No remote model.
    public static async Task Run(Fixture f,CancellationToken ct)
    {
        const string qa="fluttershy",path="route-evidence.txt",marker="INDEPENDENT-PROJECT-FACT";
        File.WriteAllText(Path.Combine(f.Workspace,path),marker);
        foreach(bool ignore in new[]{false,true}){
            int requests=0,commands=0,reads=0;bool warned=false;
            f.Reply=w=>{
                if(!Messages(w,"system").Contains("Your team member ID: "+qa))return Text("No auxiliary work.");
                Check(!Messages(w,"system").Contains("read with `job_output`")&&Messages(w,"system").Contains("Use only tools available in this phase"),"Mixed local and server-only worker guides");
                ++requests;
                Check(requests<=7,"Unbounded repeats reached provider");
                var transcript=Messages(w,"tool");
                if(transcript.Contains("Strategy blocked:",StringComparison.Ordinal)){
                    warned=true;
                    if(!ignore)return transcript.Contains(marker)?Text(marker):f.Tool("read",new{file_path=path});
                }
                // Bare exit works in both cmd.exe and /bin/sh. Whitespace/description
                // changes are immaterial; neither dispatch nor review should recur.
                return f.Tool("bash",new{command="exit"+new string(' ',requests)+"21",description="Repeat "+requests});
            };
            var stages=new List<TeamStep>();
            var result=await TeamOrchestrator.RunAsync([qa],"Report the verification result; use the project note as alternative evidence.",async(c,t)=>
                await f.Host.RunAsync(f.Workspace,f.Endpoint,f.Model,null,c.MemberId,c.Prompt,[],
                    (_,details)=>{Check(details.Contains("exit")&&details.Contains("21"),"Unexpected review");commands++;return Task.FromResult(true);},
                    (k,v)=>{if(k=="tool"&&v=="file_read")++reads;},t,c.Stage,team:c.Context),stages.Add,ct);
            if(f.ServerFault!=null)throw f.ServerFault;
            Check(warned&&commands==2,"A repeat reached the machine or was not redirected");
            if(ignore)Check(!result.Complete&&reads==0&&requests==5,"Repeated blocked work was not a bounded partial");
            else Check(!result.Complete&&reads==1&&result.Text.Contains(marker),"Alternate evidence must be retained without certifying unresolved failed commands");
            Console.WriteLine($"PASS actual local runner, two reviewed command failures; {(ignore?"ignored change → partial":"new route → fresh file evidence")}, {commands} executions, {requests} model requests.");
        }
    }
}
