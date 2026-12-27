using Canterlot.Storage;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

var scratch=Directory.CreateTempSubdirectory("canterlot-storage-test-");
int pass=0,skip=0;
void Test(string name,Action test){test();Console.WriteLine("PASS "+name);pass++;}
static void Expect(bool value){if(!value)throw new Exception("Assertion failed.");}
static void Throws<T>(Action action) where T:Exception{try{action();}catch(T){return;}throw new Exception("Expected "+typeof(T).Name);}
string Sub(string s)=>Path.Combine(scratch.FullName,s);
string Dir(string s)=>Directory.CreateDirectory(Sub(s)).FullName;
try{
    var vault=new MemoryVault();string data=Dir("data"),ws=Dir("workspace"),other=Dir("elsewhere");
    var store=new StudioStore(data,vault);const string id="rainbow-dash";
    var original=store.Profiles[0];
    Test("search credential proof is route-specific, persists, rotates, and never enables guessed endpoints",()=>{
        var p=original with{Endpoint="https://api.deepseek.com/v1"};
        Expect(!store.SearchVerified(p,"deepseek","model-fixture"));
        store.ConfirmSearch(p,"deepseek","model-fixture");
        var again=new StudioStore(data,vault);
        Expect(again.SearchVerified(p,"deepseek","model-fixture")&&!again.SearchVerified(p,"deepseek","changed"));
        Expect(!again.SearchVerified(original,"deepseek","model-fixture")&&!again.SearchVerified(p with{Id="rarity"},"deepseek","model-fixture"));
        again.ConfirmSearch(p,"brave","search-only-fixture");
        Expect(again.ReadSearchKey(p)=="search-only-fixture" && again.ReadSearchKey(original)==null && again.ReadKey(p.Id,p.Endpoint)==null);
        Expect(again.SearchVerified(p,"brave","search-only-fixture")&&!again.SearchVerified(p,"deepseek","model-fixture"));
        again.ConfirmSearch(p,"openai","model-fixture");
        Expect(again.SearchVerified(p,"openai","model-fixture")&&!again.SearchVerified(p with{Model=p.Model+"-different"},"openai","model-fixture"));
        again.ForgetSearch(p,"openai");
        Expect(!again.SearchVerified(p,"openai","model-fixture"));
        again.ForgetSearch(p,"brave");
        Expect(again.ReadSearchKey(p)==null&&!again.SearchVerified(p,"brave","search-only-fixture"));
    });
    Test("11 persistent slugs and distinct colors",()=>Expect(store.Profiles.Count==11 && store.Profiles.DistinctBy(x=>x.Id).Count()==11 && store.Profiles[1].Id=="twilight-sparkle" && store.Profiles.DistinctBy(x=>x.Color).Count()==11));
    Test("local preferences survive reopening; no background update by default",()=>{
        Expect(!store.CheckUpdatesOnStart);store.LastWorkspace=ws;store.CheckUpdatesOnStart=true;
        var s=new StudioStore(data,vault);Expect(s.LastWorkspace==ws&&s.CheckUpdatesOnStart);});
    Test("profile+endpoint isolate keys; model change retains key; explicit removal",()=>{
        store.SaveKey(id,"TEST-only-123");var s=new StudioStore(data,vault);Expect(s.ReadKey(id)=="TEST-only-123"&&s.ReadKey("rarity")==null);
        s.UpdateProfile(original with{Model="other"});Expect(s.ReadKey(id)=="TEST-only-123");
        s.UpdateProfile(original with{Endpoint="https://example.test/v1"});Expect(s.ReadKey(id)==null);s.SaveKey(id,"TEST-other-456");
        s.UpdateProfile(original);Throws<ArgumentException>(()=>s.SaveKey(id,""));Expect(s.ReadKey(id)=="TEST-only-123");s.ForgetKey(id);Expect(s.ReadKey(id)==null);
        Expect(!File.ReadAllText(Path.Combine(data,"studio-v1.json")).Contains("TEST-"));});
    Test("reject insecure endpoints, embedded secrets, fragments and unknown identifiers",()=>{
        foreach(var url in new[]{"http://provider.test/v1","https://alice:pw@host.test/v1","https://host.test/v1?key=x","https://host.test/#frag","file:///tmp/x"})
            Throws<ArgumentException>(()=>store.UpdateProfile(original with{Endpoint=url}));
        Throws<ArgumentException>(()=>store.ReadKey("../bad"));Expect(store.Profiles[0]==original);});
    Test("private scoped sessions separate folders, models, profiles and recipients",()=>{
        var sid=Guid.NewGuid().ToString("N");var chat=new ChatMessage("user","first");store.SaveSession(ws,id,new(sid,"Demo"));store.Append(ws,id,chat,sid);
        Expect(store.History(ws,id,sid).Single()==chat&&store.Sessions(ws,id).Count==2&&store.History(other,id,sid).Count==0&&store.History(ws,"rarity",sid).Count==0);
        store.UpdateProfile(original with{Endpoint="https://another.test/v1"});Expect(store.History(ws,id,sid).Count==0);store.UpdateProfile(original with{Model="new"});Expect(store.History(ws,id,sid).Count==0);
        store.UpdateProfile(original);store.Append(ws,id,new("assistant","for team"),teamScope:"team:1");
        Expect(store.History(ws,id,teamScope:"team:1").Count==1&&store.History(ws,id,teamScope:"team:2").Count==0&&store.History(ws,id).Count==0);store.ClearHistory(ws,id,sid);Expect(store.History(ws,id,sid).Count==0);});
    Test("team turn saves atomically and never replays to solo, another team or endpoint",()=>{
        var isolated=new StudioStore(Sub("team-cases"),new MemoryVault());var p=isolated.Profiles[0];
        const string team="team:v2:[rainbow,celestia]",otherTeam="team:v2:[rainbow,rarity]";
        var sid=Guid.NewGuid().ToString("N");isolated.SaveSession(ws,p,new(sid,"Команда"),team);
        isolated.SelectSession(ws,p,sid,team);isolated.AppendTurn(ws,p,sid,"task","verified result",team);
        isolated.AppendTurn(ws,p,"default","private solo note","private solo response");
        var reopened=new StudioStore(Sub("team-cases"),new MemoryVault());
        Expect(reopened.SelectedSession(ws,p,team)==sid && reopened.SelectedSession(ws,p)=="default" &&
            reopened.SelectedSession(ws,p,otherTeam)=="default" && reopened.RecentHistory(ws,p,sid,team).Select(x=>x.Text).SequenceEqual(["task","verified result"]));
        Expect(reopened.RecentHistory(ws,p,sid,otherTeam).Count==0 && reopened.RecentHistory(ws,p,sid).Count==0 &&
            reopened.RecentHistory(ws,p,"default",team).Count==0 && reopened.RecentHistory(other,p,sid,team).Count==0 &&
            reopened.RecentHistory(ws,p with{Endpoint="https://another.test/v1"},sid,team).Count==0);
    });
    Test("frozen request route resists simultaneous configuration changes",()=>{
        store.SaveKey(id,"local-old",original.Endpoint);var second=new StudioStore(data,vault);var changed=original with{Endpoint="https://other.example.test/v1",Model="changed"};second.UpdateProfile(changed);second.SaveKey(id,"new-route",changed.Endpoint);
        Expect(store.ReadKey(id,original.Endpoint)=="local-old"&&store.ReadKey(id,changed.Endpoint)=="new-route");
        store.Append(ws,original,new("user","old endpoint request"));Expect(store.History(ws,changed).Count==0&&store.History(ws,original).Count==1);
        store.ForgetKey(id,changed.Endpoint);Expect(store.ReadKey(id,original.Endpoint)=="local-old");store.UpdateProfile(original);store.ClearHistory(ws,original);
    });
    Test("unsafe session IDs, message roles and unbounded text rejected",()=>{
        Throws<ArgumentException>(()=>store.SaveSession(ws,id,new("../x","outside")));Throws<ArgumentException>(()=>store.Append(ws,id,new("system","act")));
        Throws<ArgumentException>(()=>store.Append(ws,id,new("user",new string('a',32769))));});
    Test("default conversation workspace, selected model and selected chat survive restart",()=>{
        var a=new StudioStore(Sub("chat-defaults"),vault);var p=a.Profiles[0];
        Expect(a.LastWorkspace==null && a.IsChatWorkspace(a.ChatWorkspace)&&!a.IsChatWorkspace(ws) && !a.HasConfiguredModel(p));
        a.MarkConfigured(p);var sid=Guid.NewGuid().ToString("N");a.SaveSession(a.ChatWorkspace,p,new(sid,"Greeting"));
        a.SelectSession(a.ChatWorkspace,p,sid);a.AppendTurn(a.ChatWorkspace,p,sid,"Привет","Привет, Богдан");
        var b=new StudioStore(Sub("chat-defaults"),vault);
        Expect(b.HasConfiguredModel(p)&&b.SelectedSession(b.ChatWorkspace,p)==sid&&b.Input(b.ChatWorkspace,p,sid,"А что я сказал?",[]).History.Count==2);
        Expect(b.SelectedSession(ws,p)=="default"&&b.SelectedSession(b.ChatWorkspace,a.Profiles[1])=="default");
    });
    Test("pair persistence handles long replies, bounded recall and latest session after restart",()=>{
        var isolated=new StudioStore(Sub("pair-store"),vault);var p=isolated.Profiles[0];var w=isolated.ChatWorkspace;
        isolated.AppendTurn(w,p,"default","root first",new string('x',55_000)+"longtail");
        var b=new StudioStore(Sub("pair-store"),vault);var saved=b.History(w,p);
        Expect(saved.Count==2&&saved[1].Text.Length<=32768&&saved[1].Text.EndsWith("longtail"));
        for(int i=0;i<80;i++)b.AppendTurn(w,p,"default","request "+i,"response "+i);
        var hist=b.History(w,p);Expect(hist.Count<=120&&hist[0].Role=="user"&&hist[^1].Text=="response 79");
        var input=b.Input(w,p,"default","now",[]);Expect(input.History.Count==16 && input.History[0].Role=="user"&&input.History[^1].Text=="response 79");
        Throws<ArgumentException>(()=>b.AppendTurn(w,p,"default","new"," "));Expect(b.History(w,p).SequenceEqual(hist));
    });
    Test("memory is local and opt-in; reviewed excerpts and editable notes cannot cross routes",()=>{
        var a=new StudioStore(Sub("recall-scope"),vault);var p=a.Profiles[0];var w=a.ChatWorkspace;const string req="Сделай как в прошлом чате";
        a.AppendTurn(w,p,"default","Цвет логотипа?","Пусть будет лиловый.");
        string newer=Guid.NewGuid().ToString("N");a.SaveSession(w,p,new(newer,"next chat"));
        a.AppendTurn(w,p,newer,"new question","new answer");Expect(a.Recall(w,p,newer,req,false).Count==0);
        a.PutMemory(w,p,null,"Small commits");var note=a.Memory(w,p).Entries.Single();a.PutMemory(w,p,note.Id,"Use small commits");
        Expect(!a.Input(w,p,newer,req,[]).Text.Contains("commits"));a.ConfigureMemory(w,p,true,true,"Русский, кратко");
        var b=new StudioStore(Sub("recall-scope"),vault);
        Expect(b.Recall(w,p,newer,"Привет",false).Count==0&&b.Recall(w,p,newer,"explicit",true).Count==2);
        var recall=b.Recall(w,p,newer,req,false);var approval=b.Input(w,p,newer,req,recall);var denial=b.Input(w,p,newer,req,[]);
        Expect(approval.Text.Contains("лиловый")&&approval.Text.Contains("Use small commits")&&approval.Text.Contains("Русский, кратко")&&!denial.Text.Contains("лиловый"));
        foreach(var route in new[]{p with{Model="other-model"},p with{Endpoint="https://another.test/v1"},a.Profiles[1]}){
            Expect(b.Recall(w,route,newer,req,true).Count==0&&b.Input(w,route,newer,req,[]).Text==req&&b.History(w,route,newer).Count==0);
        }
        Expect(b.Input(ws,p,newer,req,[]).Text==req);
        Throws<ArgumentException>(()=>b.PutMemory(w,p,null,"api_key=synthetic-secret-DO-NOT-STORE"));
        b.AppendTurn(w,p,"default","api_key=synthetic-secret-DO-NOT-SEND","ordinary text");
        Expect(!StudioStore.RenderExcerpts(b.Recall(w,p,newer,req,true)).Contains("DO-NOT-SEND"));
        b.DeleteMemory(w,p,note.Id);Expect(b.Memory(w,p).Entries.Length==0);
        b.ConfigureMemory(w,p,false,true,"");Expect(b.Recall(w,p,newer,req,true).Count==0&&b.Input(w,p,newer,req,recall).Text==req);
    });
    Test("read-only legacy allowlist migration keeps role/route/model and compatible vault target",()=>{
        var ld=Dir("Harmony");var ls=store.Profiles.Select(p=>new[]{p.Name,p.Role,p.Color[1..],p.Prompt}).ToArray();ls[0][1]="Legacy";
        var legacyText=JsonSerializer.Serialize(new{team=ls,@base="https://host.test/v1",model="default",routes=new Dictionary<string,string>{{"0","https://other.test/v1"}},models=new Dictionary<string,object>{{"https://other.test/v1",new Dictionary<string,string>{{"0","legacy-model"}}}},api_key="fake-old-do-not-copy"});
        File.WriteAllText(Path.Combine(ld,"settings.json"),legacyText);
        var target="Harmony/"+Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("profile/0/https://other.test/v1")));
        vault.Write(target,"TEST-vault");var s=new StudioStore(Sub("new-store"),vault,ld);Expect(s.ReadKey(id)=="TEST-vault"&&s.Profiles[0].Role=="Legacy"&&s.Profiles[0].Model=="legacy-model");
        Expect(s.Profiles[1].Model=="default"&&s.Profiles[0].Endpoint=="https://other.test/v1"&&File.ReadAllText(Path.Combine(ld,"settings.json"))==legacyText&&
            !File.ReadAllText(Path.Combine(Sub("new-store"),"studio-v1.json")).Contains("fake-old-do-not-copy"));});
    Test("malformed legacy ignored; malformed new config never overwritten",()=>{
        var ld=Dir("invalid-legacy");File.WriteAllText(Path.Combine(ld,"settings.json"),"{");var s=new StudioStore(Sub("recover"),vault,ld);
        Expect(s.MigrationWarning!=null&&s.Profiles.Count==11&&File.ReadAllText(Path.Combine(ld,"settings.json"))=="{");
        var p=Path.Combine(Sub("recover"),"studio-v1.json");File.WriteAllText(p,"{");Throws<JsonException>(()=>new StudioStore(Sub("recover"),vault));Expect(File.ReadAllText(p)=="{");});
    byte[] image=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+dLz0AAAAASUVORK5CYII=");
    string Zip(string name, params (string Name,byte[] Data)[] entries){var p=Sub(name);using var z=ZipFile.Open(p,ZipArchiveMode.Create);foreach(var (e,b) in entries){using var s=z.CreateEntry(e).Open();s.Write(b);}return p;}
    Test("private portrait + all-or-nothing ZIP mapping",()=>{
        var p=Sub("photo.png");File.WriteAllBytes(p,image);store.ImportAvatar(id,p);Expect(File.ReadAllBytes(store.AvatarPath(id)!).SequenceEqual(image));
        int n=store.ImportAvatarZip(Zip("ok.zip",("folder/01-Rarity.png",image),("Twilight.png",image)));Expect(n==2&&store.AvatarPath("rarity")!=null&&store.AvatarPath("twilight-sparkle")!=null);
        Throws<InvalidDataException>(()=>store.ImportAvatarZip(Zip("bad.zip",("applejack.png",image),("pinkie-pie.png","NOT IMAGE"u8.ToArray()))));Expect(store.AvatarPath("applejack")==null);});
    Test("unsafe ZIP paths, oversized expansion and giant image rejected",()=>{
        Throws<InvalidDataException>(()=>store.ImportAvatarZip(Zip("escape.zip",("../rainbow-dash.png",image))));
        Throws<InvalidDataException>(()=>store.ImportAvatarZip(Zip("big.zip",("rarity.png",new byte[8*1024*1024+1]))));
        var giant=(byte[])image.Clone();giant[16]=0xff;string p=Sub("giant.png");File.WriteAllBytes(p,giant);Throws<InvalidDataException>(()=>store.ImportAvatar(id,p));});
    if(!OperatingSystem.IsWindows())Test("non-Windows vault refuses persistence",()=>Throws<PlatformNotSupportedException>(()=>new WindowsCredentialVault().Write("test","dummy")));
    if(OperatingSystem.IsWindows())Test("native Windows Credential Manager survives independent instances",()=>{
        var t="CanterlotStudio/test/"+Guid.NewGuid().ToString("N");var v=new WindowsCredentialVault();
        try{Expect(v.Read(t)==null);v.Write(t,"synthetic-only");Expect(new WindowsCredentialVault().Read(t)=="synthetic-only");}
        finally{v.Delete(t);}Expect(v.Read(t)==null);});
    else{Console.WriteLine("SKIP native Windows Credential Manager (requires Windows)");skip++;}
    Console.WriteLine($"Storage: {pass} passed, {skip} skipped.");
}finally{scratch.Delete(true);}
sealed class MemoryVault : ICredentialVault {
    readonly Dictionary<string,string> data=new();
    public string? Read(string t)=>data.GetValueOrDefault(t);
    public void Write(string t,string v)=>data[t]=v;
    public void Delete(string t)=>data.Remove(t);
}
