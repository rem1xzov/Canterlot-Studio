using System.Text.Json;
namespace Canterlot.Storage;

/// <summary>Local per-user storage. Keys never enter these JSON models.</summary>
public sealed partial class StudioStore
{
    internal readonly string Root;
    readonly string? legacy;
    readonly ICredentialVault vault;
    const int SettingsCap=384*1024, HistoryCap=1024*1024, TextCap=32768, HistoryRows=120;
    sealed record Settings(int Version,PonyProfile[] Profiles,string? LastWorkspace,bool CheckUpdatesOnStart=false);
    public string? MigrationWarning {get; private set;}
    string ConfigPath => Path.Combine(Root,"studio-v1.json");

    public StudioStore(string? dataRoot=null,ICredentialVault? vault=null,string? legacyFolder=null)
    {
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Root=Disk.LocalPath(dataRoot??Path.Combine(local,"Canterlot Studio"));
        this.vault=vault??new WindowsCredentialVault();
        legacy=legacyFolder is not null?Disk.LocalPath(legacyFolder):
            dataRoot is null?Path.Combine(local,"Harmony"):null;
        Directory.CreateDirectory(Root);
        using var guard=Lock();
        if(File.Exists(ConfigPath)){_=ReadSettings();return;}
        var roster=Catalog.Defaults.ToArray();
        if(legacy is not null)
        {
            try {roster=LegacySettings.Read(legacy);}
            catch(Exception e) when(e is IOException or InvalidDataException or ArgumentException or JsonException or InvalidOperationException or KeyNotFoundException)
            {MigrationWarning="Previous settings could not be imported. The original files were not changed.";}
        }
        WriteSettings(new(1,roster,null));
    }
    FileStream Lock() => new(Disk.LocalPath(Path.Combine(Root,".storage.lock")),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    Settings ReadSettings(){
        var s=Disk.Json<Settings>(ConfigPath,SettingsCap);
        if(s.Version!=1 || s.Profiles?.Length!=11)throw new InvalidDataException("Unsupported or damaged settings; original retained.");
        var pp=s.Profiles.Select((p,i)=>p is not null&&p.Id==Catalog.Defaults[i].Id?Catalog.Validate(p):throw new InvalidDataException("Invalid profile order.")).ToArray();
        return s with {Profiles=pp};
    }
    void WriteSettings(Settings s)=>Disk.WriteJson(ConfigPath,s,SettingsCap);
    public IReadOnlyList<PonyProfile> Profiles=>Array.AsReadOnly(ReadSettings().Profiles);
    public bool CheckUpdatesOnStart {get=>ReadSettings().CheckUpdatesOnStart;set{using var guard=Lock();WriteSettings(ReadSettings() with{CheckUpdatesOnStart=value});}}
    public string? LastWorkspace {
        get=>ReadSettings().LastWorkspace;
        set{using var guard=Lock();var p=value is null?null:Workspace(value);WriteSettings(ReadSettings() with{LastWorkspace=p});}
    }
    public void UpdateProfile(PonyProfile profile)
    {
        var p=Catalog.Validate(profile);using var guard=Lock();var s=ReadSettings();
        s.Profiles[Catalog.Index(p.Id)]=p;WriteSettings(s);
    }
    // Preserve the published Harmony credential slot names (profile index + canonical endpoint).
    PonyProfile Profile(string id)=>ReadSettings().Profiles[Catalog.Index(id)];
    static string Target(string id,string endpoint) =>
        "Harmony/"+Disk.Hash("profile/"+Catalog.Index(id).ToString(System.Globalization.CultureInfo.InvariantCulture)+"/"+Catalog.Endpoint(endpoint));
    public string? ReadKey(string profileId)=>ReadKey(profileId,Profile(profileId).Endpoint);
    public string? ReadKey(string profileId,string expectedEndpoint)=>vault.Read(Target(profileId,expectedEndpoint));
    public void SaveKey(string profileId,string key)=>SaveKey(profileId,key,Profile(profileId).Endpoint);
    public void SaveKey(string profileId,string key,string expectedEndpoint)
    {
        if(string.IsNullOrWhiteSpace(key)||key.Length>1280||key.Any(char.IsControl))throw new ArgumentException("Enter a nonempty API key.");
        using var guard=Lock();var target=Target(profileId,expectedEndpoint);
        vault.Write(target,key);if(vault.Read(target)!=key)throw new IOException("Windows did not confirm the stored key.");
    }
    public void ForgetKey(string profileId)=>ForgetKey(profileId,Profile(profileId).Endpoint);
    public void ForgetKey(string profileId,string expectedEndpoint){using var guard=Lock();var target=Target(profileId,expectedEndpoint);vault.Delete(target);if(vault.Read(target)!=null)throw new IOException("Windows did not confirm removal.");}
    static string Workspace(string root){var p=Path.TrimEndingDirectorySeparator(Disk.LocalPath(root));return Directory.Exists(p)?p:throw new DirectoryNotFoundException("Workspace no longer exists.");}
    string Scope(string workspace,PonyProfile profileSnapshot,string? teamScope){
        if(teamScope is not null&&(teamScope.Length==0||teamScope.Length>16384))throw new ArgumentException("Invalid team scope.");
        var p=Catalog.Validate(profileSnapshot);
        string w=Workspace(workspace); if(OperatingSystem.IsWindows())w=w.ToUpperInvariant();
        return Path.Combine(Root,"sessions",Disk.Hash(JsonSerializer.Serialize(new[]{w,p.Id,p.Endpoint,p.Model,teamScope??string.Empty})));
    }
    static string SessionId(string id)=>id=="default"||id.Length==32 && id.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f')?id:throw new ArgumentException("Invalid session ID.");
    string SessionPath(string folder,string id)=>Path.Combine(folder,SessionId(id)+".json");
    static bool Valid(ChatMessage r)=>r!=null&&r.Role is "assistant" or "user" && r.Text!=null && r.Text.Length<=TextCap;
    static List<ChatMessage> LoadRows(string path)
    {
        if(!File.Exists(path))return [];
        var rows=Disk.Json<List<ChatMessage>>(path,HistoryCap);
        if(rows.Count>HistoryRows||!rows.All(Valid))throw new InvalidDataException("Invalid session; original retained.");
        return rows;
    }
    static List<ChatSession> LoadIndex(string folder)
    {
        var path=Path.Combine(folder,"index.json");if(!File.Exists(path))return [new("default","Чат")];
        var rows=Disk.Json<List<ChatSession>>(path,64*1024);
        if(rows.Count>60||rows.Count==0||rows[0]?.Id!="default"||rows.Any(s=>s==null||SessionId(s.Id)!=s.Id||!TitleValid(s.Title))||rows.DistinctBy(x=>x.Id).Count()!=rows.Count)
            throw new InvalidDataException("Invalid session index.");
        return rows;
    }
    static bool TitleValid(string? s)=>!string.IsNullOrWhiteSpace(s)&&s.Length<=100&&!s.Any(char.IsControl);
    public IReadOnlyList<ChatSession> Sessions(string workspace,string id,string? teamScope=null)=>Sessions(workspace,Profile(id),teamScope);
    public IReadOnlyList<ChatSession> Sessions(string workspace,PonyProfile profileSnapshot,string? teamScope=null)=>LoadIndex(Scope(workspace,profileSnapshot,teamScope));
    public void SaveSession(string workspace,string id,ChatSession session,string? teamScope=null)=>SaveSession(workspace,Profile(id),session,teamScope);
    public void SaveSession(string workspace,PonyProfile profileSnapshot,ChatSession session,string? teamScope=null)
    {
        SessionId(session.Id);if(!TitleValid(session.Title))throw new ArgumentException("Invalid session title.");
        using var guard=Lock();var folder=Scope(workspace,profileSnapshot,teamScope);var rows=LoadIndex(folder);
        var i=rows.FindIndex(s=>s.Id==session.Id);if(i<0){if(rows.Count>=60)throw new InvalidOperationException("Session limit reached.");rows.Add(session);}else rows[i]=session;
        Disk.WriteJson(Path.Combine(folder,"index.json"),rows,64*1024);
    }
    public IReadOnlyList<ChatMessage> History(string workspace,string id,string session="default",string? teamScope=null)=>History(workspace,Profile(id),session,teamScope);
    public IReadOnlyList<ChatMessage> History(string workspace,PonyProfile profileSnapshot,string session="default",string? teamScope=null)=>LoadRows(SessionPath(Scope(workspace,profileSnapshot,teamScope),session));
    public void Append(string workspace,string id,ChatMessage message,string session="default",string? teamScope=null)=>Append(workspace,Profile(id),message,session,teamScope);
    public void Append(string workspace,PonyProfile profileSnapshot,ChatMessage message,string session="default",string? teamScope=null)
    {
        if(!Valid(message))throw new ArgumentException("Chat message exceeds limits or has invalid role.");
        using var guard=Lock();var folder=Scope(workspace,profileSnapshot,teamScope);
        if(!LoadIndex(folder).Any(s=>s.Id==session))throw new ArgumentException("Unknown session.");
        var path=SessionPath(folder,session);var rows=LoadRows(path);rows.Add(message);
        // Keep a bounded suffix in complete pairs when possible; never silently truncate individual messages.
        byte[] data;
        while(true){
            if(rows.Count<=HistoryRows&&(data=JsonSerializer.SerializeToUtf8Bytes(rows)).Length<=HistoryCap)break;
            rows.RemoveAt(0);if(rows.Count>1&&rows[0].Role=="assistant")rows.RemoveAt(0);
        }
        Disk.Write(path,data,HistoryCap);
    }
    public void ClearHistory(string workspace,string id,string session="default",string? teamScope=null)=>ClearHistory(workspace,Profile(id),session,teamScope);
    public void ClearHistory(string workspace,PonyProfile profileSnapshot,string session="default",string? teamScope=null){
        using var guard=Lock();var path=Disk.LocalPath(SessionPath(Scope(workspace,profileSnapshot,teamScope),session));if(File.Exists(path))File.Delete(path);
    }
}
