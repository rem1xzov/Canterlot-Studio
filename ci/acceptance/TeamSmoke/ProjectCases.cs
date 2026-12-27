using Canterlot.Studio;
using static Fixture;

static class ProjectCases
{
    // One reviewer decision never stands in for another member's changes. These are fresh,
    // disposable filenames. Verify the bytes on disk independently of the model's prose.
    public static async Task Run(Fixture f,CancellationToken stop)
    {
        const string lead="princess-celestia",a="rainbow-dash",b="rarity";
        const string kept="ORIGINAL",fresh="New fixture text.",first="denied.txt",second="accepted.txt";
        File.WriteAllText(Path.Combine(f.Workspace,first),kept);
        int start=f.Requests,askedA=0,askedB=0,reviewsA=0,reviewsB=0;bool sawBytes=false;
        TeamCall? call=null;
        f.Reply=w=>{
            var c=call??throw new IOException("Unexpected model request");
            var user=Messages(w,"user");var system=Messages(w,"system");
            if(!system.Contains("Your team member ID: "+c.MemberId))return Text("No auxiliary findings.");
            var toolText=Messages(w,"tool");
            if(c.Phase=="plan")return Text("Check the two workspace samples.");
            if(c.MemberId==a){
                if(askedA++==0)return f.Tool("read",new{file_path=first});
                if(askedA==2)return f.Tool("write",new{file_path=first,content="NEVER WRITE THIS"});
                return Text("The user declined the first file.");
            }
            if(c.MemberId==b){
                if(askedB++==0)return f.Tool("write",new{file_path=second,content=fresh});
                return Text("See second sample.");
            }
            if(c.Phase=="synthesize" && !toolText.Contains(fresh)){
                Check(user.Contains("See second sample."),"Peer work not handed to lead");
                return f.Tool("read",new{file_path=second});
            }
            sawBytes=toolText.Contains(fresh);return Text("The two workspace samples have been reviewed.");
        };
        var team=await TeamOrchestrator.RunAsync([a,b,lead],"Review two sample text files in the project.",async(c,t)=>{
            call=c;
            return await f.Host.RunAsync(f.Workspace,f.Endpoint,f.Model,null,c.MemberId,c.Prompt,[],
                (title,details)=>{
                    if(c.MemberId==a&&title.Contains(first)&&details.Contains("NEVER WRITE THIS")){reviewsA++;return Task.FromResult(false);}
                    if(c.MemberId==b&&title.Contains(second)&&details.Contains(fresh)){reviewsB++;return Task.FromResult(true);}
                    throw new Exception("Unexpected approval in disposable test");
                },(_,_)=>{},t,c.Stage,team:c.Context);
        },_=>{},stop);
        if(f.ServerFault!=null)throw f.ServerFault;
        Check(File.ReadAllText(Path.Combine(f.Workspace,first))==kept,"Declined change touched disk");
        Check(File.Exists(Path.Combine(f.Workspace,second))&&File.ReadAllText(Path.Combine(f.Workspace,second))==fresh,"Approved change did not reach disk");
        Check(!team.Complete&&reviewsA==1&&reviewsB==1&&sawBytes,$"Missing authorization, peer read or final report: completed={team.Complete}, refused={reviewsA}, approved={reviewsB}, peerRead={sawBytes}; summary={team.Text}");
        Check(team.Text.Contains("сохранений файлов: 1; запущено команд: 0"), "Unverified or incorrect aggregate tool evidence");
        Check(!team.Text.Contains("за прогон ни один файл не изменён",StringComparison.OrdinalIgnoreCase), "Lead asserted no project changes despite the approved edit");
        Console.WriteLine($"PASS actual pinned worker tools: denied edit preserved bytes, separately approved edit written in same workspace and read back by lead. {f.Requests-start} loopback requests.");
    }
}
