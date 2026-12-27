using Canterlot.Studio;
using System.Text.Json;
using static Fixture;

static class RecoveryCase
{
    const string Lead="princess-celestia",Dash="rainbow-dash",QA="fluttershy",Name="edge-window.cjs";
    const string Query="Implement the exact-size sliding window and handle empty input.";
    const string Old="module.exports = () => { throw Error('not implemented'); };";
    const string New="module.exports = (values, size) => size > 0 ? values.slice(-size) : [];";
    static readonly string[] Ids=[Lead,Dash,QA];
    static readonly string Plan=JsonSerializer.Serialize(new{kind="edit",requirements=new[]{
        new{quote="exact-size sliding window",check="the result stays bounded"},new{quote="empty input",check="returns no entries"},
        new{quote="invented criterion",check="SHOULD_NOT_APPEAR_AS_A_VERIFIED_QUOTE"}}});
    public static async Task Run(Fixture f,CancellationToken ct)
    {
        File.WriteAllText(Path.Combine(f.Workspace,Name),Old);
        File.WriteAllText(Path.Combine(f.Workspace,"edge-window.test.cjs"),"""
            const test=require('node:test'),assert=require('node:assert/strict'),window=require('./edge-window.cjs')
            test('bounded result',()=>assert.deepEqual(window([2,4,8],2),[4,8]))
            """);
        foreach(bool deny in new[]{false,true}){
            File.WriteAllText(Path.Combine(f.Workspace,Name),Old);
            var events=new List<TeamCall>();TeamCall? active=null;int writeRequests=0,commands=0,writerStep=0,reserveStep=0,qaStep=0;
            bool qaSawEdge=false;
            const string EdgeCmd="node -e \"require('node:assert/strict').deepEqual(require('./edge-window.cjs')([],3),[])\"";
            f.Reply=w=>{
                var c=active!;var system=Messages(w,"system");if(!system.Contains("Your team member ID: "+c.MemberId))return Text("No auxiliary work.");
                var tools=Tools(w);
                if(c.Phase=="plan")return Text(Plan);
                if(c.Phase=="synthesize")return Text("TEAM-SUMMARY");
                if(c.MemberId==Dash){
                    if(writerStep++==0)return f.Tool("write",new{file_path=Name,content=New});
                    return Text("I cannot save the implementation.");
                }
                if(c.Phase=="recover"){
                    Check(c.MemberId==Lead&&c.Stage=="implement"&&tools.Overlaps(["write","edit","file_write"]),"Incorrect recovery owner or permission");
                    Check(c.Prompt.Contains("Ownership transfer") && c.Prompt.Contains(Name),"Missing takeover or path");
                    if(reserveStep++==0)return f.Tool("read",new{file_path=Name});
                    if(reserveStep==2)return f.Tool("write",new{file_path=Name,content=New});
                    return Text("Repair stage finished. QA must verify.");
                }
                if(c.MemberId==QA){
                    Check(!tools.Overlaps(["write","edit","file_write","str_replace_editor"]) && tools.Contains("bash"),"QA has wrong capabilities");
                    Check(c.Prompt.Contains("empty input")&&c.Prompt.Contains("boundary examples"),"QA acceptance context missing");
                    if(deny)return Text("Not verified: denied action.");
                    if(qaStep++==0)return f.Tool("bash",new{command=EdgeCmd});
                    if(qaStep==2){qaSawEdge=Messages(w,"tool").Contains("exit 0");return f.Tool("bash",new{command="node --test"});}
                    return Text("Independent checks complete.");
                }
                throw new IOException("Unexpected stage");
            };
            var result=await TeamOrchestrator.RunAsync(Ids,Query,async(c,t)=>{
                events.Add(c);active=c;
                return await f.Host.RunAsync(f.Workspace,f.Endpoint,f.Model,null,c.MemberId,c.Prompt,[],
                    (title,details)=>{
                        if(c.Phase=="recover"&&title.Contains(Name)&&details.Contains("values.slice")){writeRequests++;return Task.FromResult(!deny);}
                        if(c.MemberId==QA && title.Contains("команду") && (details.Contains(EdgeCmd)||details.Contains("node --test"))){commands++;return Task.FromResult(!deny);}
                        throw new IOException("Unexpected consent request");
                    },(_,_)=>{},t,c.Stage,team:c.Context);
            },_=>{},ct);
            if(f.ServerFault!=null)throw f.ServerFault;
            Check(result.Calls==5 && events.Select(x=>x.Phase).SequenceEqual(["plan","work","recover","work","synthesize"]) && writeRequests==1,"Unexpected team schedule / approvals: "+result.Calls+" / "+writeRequests);
            Check(result.Complete==!deny && File.ReadAllText(Path.Combine(f.Workspace,Name))==(deny?Old:New),"Unreconciled saved repair or false completion: "+result.Text);
            Check(deny?commands==0:qaSawEdge&&commands==2&&result.Text.Contains("Восстановление подтверждено"),"Boundary or suite not actually confirmed");
        }
        Console.WriteLine("PASS real pinned scheduler and core: failed write, explicit alternate Celestia edit, independent approved QA edge probe plus full positive node suite; denied recovery never changes bytes, no second handoff or false success.");
        await Policy(ct);
    }
    static async Task Policy(CancellationToken ct)
    {
        static JsonElement J(object value)=>JsonSerializer.SerializeToElement(value);
        foreach(var mode in new[]{"unrelated","unknown-target","unknown-red","false-pass","stale","failed-edge","writer-red","qa-denied","simple","post-qa"}){
            var calls=new List<TeamCall>();int checks=0;
            var result=await TeamOrchestrator.RunAsync(Ids,Query,(c,t)=>{
                calls.Add(c);if(c.Phase=="plan")return Task.FromResult(Plan);
                if(c.MemberId==Dash){
                    if(mode is "post-qa" or "writer-red" or "qa-denied")c.Context.Record("file_write",J(new{path=Name}),"Сохранено: "+Name,false,false);
                    else if(mode is not ("unknown-target" or "unknown-red"))c.Context.Record("file_write",J(new{path=Name}),"Failed to write",true,false);
                    if(mode=="writer-red")c.Context.Record("bash",J(new{command="node --test"}),"exit 1",true,true);
                }
                if(c.Phase=="recover"){
                    var target=mode is "unrelated" or "unknown-target"?"unrelated.md":Name;
                    c.Context.Record("file_write",J(new{path=target}),"Сохранено: "+target,false,false);
                }
                if(c.MemberId==QA){
                    if(mode=="qa-denied"){c.Context.Refusals.Add("denial");return Task.FromResult("All good.");}
                    if(mode=="writer-red")return Task.FromResult("All good.");
                    if(mode=="failed-edge")c.Context.Record("bash",J(new{command="node -e boundary"}),"exit 1",true,true);
                    var failed=mode is ("post-qa" or "unknown-red") && checks==0;
                    var cmd=mode=="false-pass"?"echo passed":"node --test";
                    c.Context.Record("bash",J(new{command=cmd}),failed?"exit 1":"exit 0\n# tests 1\n# suites 0\n# pass 1\n# fail 0\n# cancelled 0\n# skipped 0\n# todo 0\n",failed,true);
                    if(mode=="stale")c.Context.Record("bash",J(new{command="echo later"}),"exit 0",false,true);
                    checks++;
                }
                return Task.FromResult("Every test passed, according to the model.");
            },_=>{},ct);
            Check(result.Complete==(mode is "simple" or "post-qa" or "unknown-red"),"False recovery status: "+mode);
            if(mode=="post-qa")Check(calls.Select(x=>x.Phase).SequenceEqual(["plan","work","work","recover","recheck","synthesize"]),"No independent recheck after failed QA");
        }
        // Keep all user bytes, including long UTF-16 content, and cap optional handoffs.
        var longTask=new string('Я',26820)+new string('"',180);
        var all=CharacterVoice.Roster.Select(x=>x.Id).ToArray();
        var stress=await TeamOrchestrator.RunAsync(all,longTask,(c,t)=>{
            Check(c.Prompt.Length<=32000 && c.Prompt.StartsWith(longTask,StringComparison.Ordinal),"Prompt overflow or task clipping");
            if(c.Phase=="plan")return Task.FromResult(JsonSerializer.Serialize(new{kind="edit",requirements=Enumerable.Range(1,8).Select(i=>new{quote=new string('"',170+i),check=new string((char)1,150)})}));
            if(c.MemberId==Dash && c.Stage=="implement")c.Context.Record("file_write",J(new{path=new string((char)1,800)}),"Rejected path",true,false);
            return Task.FromResult(new string((char)1,800));
        },_=>{},ct);
        Check(stress.Calls==12&&!stress.Complete,"Full roster cap/reserved prompt");
        var textOnly=await TeamOrchestrator.RunAsync(Ids,Query,(_,_)=>Task.FromResult("Done."),_=>{},ct);
        Check(!textOnly.Complete&&textOnly.Text.Contains("не подтвердил вид задачи"),"Malformed plan plus unsupported text became verified execution");
        var greenOnly=await TeamOrchestrator.RunAsync(Ids,Query,(c,_)=>{
            if(c.MemberId==QA)c.Context.Record("bash",J(new{command="node --test"}),"exit 0\n# tests 1\n# suites 0\n# pass 1\n# fail 0\n# cancelled 0\n# skipped 0\n# todo 0\n",false,true);
            return Task.FromResult("Done.");
        },_=>{},ct);
        Check(!greenOnly.Complete,"Malformed plan + pre-existing green suite cannot verify an edit");
        var invalid=TeamAcceptance.Read(Query,Plan);
        Check(invalid.ExpectsEdit&&invalid.Checks.Count==2&&!invalid.Wire().Contains("invented criterion"),"Unattributed model criteria accepted");
        Console.WriteLine("PASS bounded takeover receipt: wrong file, unverified shell, stale pass remain partial; fresh reviewed save plus verified project suite restores completion, QA failure triggers one handoff and independent recheck.");
    }
}
