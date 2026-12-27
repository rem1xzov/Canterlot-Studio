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
    Test("frozen request route resists simultaneous configuration changes",()=>{
        store.SaveKey(id,"local-old",original.Endpoint);var second=new StudioStore(data,vault);var changed=original with{Endpoint="https://other.example.test/v1",Model="changed"};second.UpdateProfile(changed);second.SaveKey(id,"new-route",changed.Endpoint);
        Expect(store.ReadKey(id,original.Endpoint)=="local-old"&&store.ReadKey(id,changed.Endpoint)=="new-route");
        store.Append(ws,original,new("user","old endpoint request"));Expect(store.History(ws,changed).Count==0&&store.History(ws,original).Count==1);
        store.ForgetKey(id,changed.Endpoint);Expect(store.ReadKey(id,original.Endpoint)=="local-old");store.UpdateProfile(original);store.ClearHistory(ws,original);
    });
    Test("unsafe session IDs, message roles and unbounded text rejected",()=>{
        Throws<ArgumentException>(()=>store.SaveSession(ws,id,new("../x","outside")));Throws<ArgumentException>(()=>store.Append(ws,id,new("system","act")));
        Throws<ArgumentException>(()=>store.Append(ws,id,new("user",new string('a',32769))));});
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
