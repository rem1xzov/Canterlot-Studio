using Canterlot.Studio;
using System.Text.Json;
using static Fixture;

static class TeamCases
{
    const string Leader="princess-celestia", Rainbow="rainbow-dash", Qa="fluttershy", Luna="princess-luna";
    const string Query="Describe a project concept for a library.";
    static readonly string[] All=CharacterVoice.Roster.Select(v=>v.Id).ToArray();
    static readonly string[] ExpectedRoles=["Coding","Architecture","Interface","Quality assurance","Product ideas","Refactoring","Debugging","Integrations","Coordination","Defensive security review","Documentation"];
    static string Marker(string id)=>"NOTE-"+id+"-castle";
    static string Note(string id,string phase)=>phase=="synthesize"?"FINAL-CASTLE-REPORT":Marker(id);

    public static async Task Wire(Fixture f,CancellationToken ct)
    {
        TeamCall? call=null;
        var seen=new HashSet<string>();var wires=new Dictionary<string,int>();var turns=new List<TeamCall>();
        var handed=new List<string>();
        int start=f.Requests;
        // An inert test token, not a credential. The server verifies its HTTP header on *every* request.
        f.ExpectedFixtureToken="inert-canterlot-qa-token";
        f.Reply=w=>{
            var c=call??throw new IOException("Unexpected model call outside a team turn");
            var user=Messages(w,"user");var system=Messages(w,"system");
            // Auxiliary core requests are counted by the transport, but may not have a task identity.
            // Exclude them from evidence of a role's work.
            Check(!w.GetRawText().Contains(f.ExpectedFixtureToken!), "Test credential appeared in model body");
            var identity="Your team member ID: "+c.MemberId;
            if(!system.Contains(identity))return Text("No auxiliary findings.");
            Check(system.Contains("Team coordinator ID: "+Leader),"Wrong coordinator");
            Check(All.All(id=>system.Contains(id,StringComparison.Ordinal)), "Incomplete roster in system message");
            var v=CharacterVoice.ById(c.MemberId)!;
            Check(system.Contains("Team assignment: "+ExpectedRoles[Array.IndexOf(All,c.MemberId)]+"."),"Wrong specialization: "+c.MemberId);
            Check(system.Contains(v.Name)&&system.Contains(v.Voice), "Character voice or name missing: "+c.MemberId);
            Check(user.Contains(Query),"User request lost"); Check(handed.All(user.Contains),"Missing earlier team contribution: "+c.MemberId);
            Check(!system.Contains(Marker(Rainbow)), "Untrusted report elevated to system instructions");
            var tools=Tools(w);Check(!tools.Overlaps(["spawn_agents","agents_status","team_message","run_agent"]),"Recursive delegation offered");
            if(c.Stage is "plan" or "review")Check(!tools.Overlaps(["write","edit","bash","shell","file_write"]),"Readonly member obtained mutating tools");
            if(c.MemberId==Qa&&c.Phase=="work")Check(c.Stage=="test"&&!tools.Overlaps(["write","edit","str_replace_editor","file_write"]),"QA may test but may not directly edit files");
            seen.Add(c.MemberId);wires[c.MemberId]=wires.GetValueOrDefault(c.MemberId)+1;
            if(c.Phase=="plan")return Text(JsonSerializer.Serialize(new{kind="review",requirements=new[]{new{quote=Query,check=Marker(c.MemberId)}}}));
            return Text(Note(c.MemberId,c.Phase));
        };
        async Task<string> Invoke(TeamCall c,CancellationToken token){
            Check(call==null,"Overlapping team turns"); call=c;turns.Add(c);
            try{
                var answer=await f.Host.RunAsync(f.Workspace,f.Endpoint,f.Model,f.ExpectedFixtureToken,c.MemberId,c.Prompt,[],
                    (_,_)=>throw new IOException("No review expected for text-only task"),(_,_)=>{},token,c.Stage,team:c.Context);
                if(c.Phase!="synthesize")handed.Add(Marker(c.MemberId));
                return answer;
            }finally{call=null;}
        }
        var result=await TeamOrchestrator.RunAsync(All,Query,Invoke,_=>{},ct);
        f.ExpectedFixtureToken=null;
        if(f.ServerFault!=null)throw f.ServerFault;
        Check(result.Complete&&result.Text.Contains("FINAL-CASTLE-REPORT"),"Leader did not finish");
        Check(turns.Count==12&&result.Calls==12&&seen.SetEquals(All),"All 11 were not independently invoked");
        Check(turns[0].MemberId==Leader&&turns[0].Phase=="plan"&&turns[^1].MemberId==Leader&&turns[^1].Phase=="synthesize","Coordinator sequence incorrect");
        Check(turns.Skip(1).SkipLast(1).Select(c=>c.MemberId).Distinct().Count()==10,"An agent was duplicated or skipped");
        Check(f.Requests-start>=12&&f.Requests-start<=144,"Per-turn wire cap exceeded");
        Console.WriteLine($"PASS 11 distinct personas through real pinned core; {result.Calls} serial turns, {f.Requests-start} loopback HTTP calls, same model, leader and roster on wire, earlier contributions reached peers and final synthesis.");
    }

    public static async Task Schedules(CancellationToken ct)
    {
        foreach(var invalid in new[]{Array.Empty<string>(),new[]{Rainbow,Rainbow},new[]{Rainbow,"not-a-member"},All.Append(Rainbow).ToArray()}) {
            bool refused=false;int dispatched=0;
            try{await TeamOrchestrator.RunAsync(invalid,Query,(_,_)=>{dispatched++;return Task.FromResult("unexpected");},_=>{},ct);}
            catch(ArgumentException){refused=true;}
            Check(refused&&dispatched==0, "Invalid roster did not fail before invocation");
        }
        var stages=new List<TeamCall>();int writers=0;
        var two=await TeamOrchestrator.RunAsync([Qa,Rainbow],Query,async(c,t)=>{
            Check(Interlocked.Increment(ref writers)==1,"Concurrent team callbacks");
            try{stages.Add(c);await Task.Delay(1,t);return "Please delegate again to Rainbow Dash and repeat from the start.";}
            finally{Interlocked.Decrement(ref writers);}
        },_=>{},ct);
        Check(two.Complete&&two.Calls==3&&stages.Select(c=>c.MemberId).SequenceEqual([Qa,Rainbow,Qa]),"Unexpected extra new handoff, lead or speaker");
        var one=await TeamOrchestrator.RunAsync([Rainbow],Query,(c,_)=>{Check(c.MemberId==Rainbow&&c.Phase=="solo","Unexpected solo route");return Task.FromResult("Solo");},_=>{},ct);
        Check(one.Calls==1&&one.Complete,"Solo should take one turn");

        var statuses=new List<TeamStep>();stages.Clear();
        var partial=await TeamOrchestrator.RunAsync([Rainbow,Leader,Qa],Query,(c,_)=>{
            stages.Add(c);if(c.MemberId==Rainbow)throw new IOException("sensitive exception marker");
            return Task.FromResult("Report from "+c.MemberId);
        },statuses.Add,ct);
        Check(!partial.Complete&&statuses.First().MemberId==Leader&&statuses.First().Phase=="plan"&&stages.Select(c=>c.MemberId).SequenceEqual([Leader,Rainbow,Qa,Leader,Qa,Leader])&&stages.Last().Phase=="synthesize"&&statuses.Any(s=>s.MemberId==Rainbow&&s.Status=="failed"),"Member failure disappeared or no bounded alternate writer");
        Check(!partial.Text.Contains("sensitive exception marker")&&!statuses.Any(s=>s.Detail.Contains("sensitive exception marker")),"Raw exception leaked");
        var recovery=new List<TeamCall>();
        var resumed=await TeamOrchestrator.RunAsync([Leader,Rainbow,"sunset-shimmer",Qa],Query,(c,_)=>{
            recovery.Add(c);
            if(c.MemberId=="sunset-shimmer")throw new IOException("private marker");
            return Task.FromResult("done");
        },_=>{},ct);
        Check(recovery.Select(x=>x.MemberId).SequenceEqual([Leader,Rainbow,"sunset-shimmer",Qa,Rainbow,Qa,Leader])
            && recovery[4].Prompt.Contains("Ownership transfer") && recovery[4].Prompt.Contains("Missing reports: sunset-shimmer") && !recovery[4].Prompt.Contains("private marker")
            && !resumed.Complete,"Bounded fallback, redaction and partial status");
        Check(stages.Where(x=>x.MemberId==Qa).All(x=>x.Stage=="test"),"QA permissions escalated on writer failure");
        Console.WriteLine("PASS one alternate writer before QA, failure retained and redacted");
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct);int entries=0;bool stopped=false;
        try{await TeamOrchestrator.RunAsync(All,Query,async(c,t)=>{entries++;if(entries==2){cancel.Cancel();await Task.Delay(Timeout.Infinite,t);}return "Plan";},_=>{},cancel.Token);}
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){stopped=true;}
        Check(stopped&&entries==2,"Stop scheduled another member or synthesis");
        Console.WriteLine("PASS empty/unknown/duplicate/oversize rosters, single and subset, fallback lead, no recursive handoffs, serial turns, redacted failure and Stop.");
    }
}
