using Canterlot.Studio;
using System.Text.Json;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

sealed partial class Studio
{
    // An API key saved for chat is not evidence that the same account has search entitlement.
    (string engine,string? secret) CurrentSearch(){
        var p=Profile;
        if(Providers.Find(p.Endpoint)?.Cli!=null)return ("",null);
        var native=VerifiedSearch.NativeProvider(p.Endpoint);
        if(native!=""){
            var k=store.ReadKey(p.Id,p.Endpoint);
            if(store.SearchVerified(p,native,k))return (native,k);
        }
        var separate=store.ReadSearchKey(p);
        return store.SearchVerified(p,VerifiedSearch.Brave,separate)?(VerifiedSearch.Brave,separate):("",null);
    }
    object SearchState(){
        var p=Profile; bool supported=Providers.Find(p.Endpoint)?.Cli==null;
        if(sourceScope!=""&&SearchScope()!=sourceScope){searchSources.Clear();sourceScope="";}
        var (engine,_)=CurrentSearch();var native=VerifiedSearch.NativeProvider(p.Endpoint);
        return new{provider=VerifiedSearch.Label(engine),verified=engine!="",canVerify=supported,separateSaved=supported&&!string.IsNullOrEmpty(store.ReadSearchKey(p)),
            nativeProvider=native,nativeLabel=VerifiedSearch.Label(native),nativeAvailable=native!=""&&!string.IsNullOrEmpty(store.ReadKey(p.Id,p.Endpoint)),probe=VerifiedSearch.Probe};
    }
    string sourceScope="";
    string SearchScope()=>JsonSerializer.Serialize(new[]{root,session,Profile.Id,Profile.Endpoint,Profile.Model,TeamScope()??""});
    readonly HashSet<string> searchSources=new(StringComparer.Ordinal);
    void ClearSearchSources(){
        searchSources.Clear();sourceScope="";Post(new{type="searchSources",provider="",results=Array.Empty<VerifiedSearch.Row>(),clear=true});
    }
    VerifiedSearch? SearchForTurn(bool enabled){
        ClearSearchSources();
        if(!enabled)return null;
        sourceScope=SearchScope();var scope=sourceScope;
        var p=Profile;
        var (engine,secret)=CurrentSearch();
        if(secret==null)throw new ArgumentException("Сначала подтвердите доступ к веб-поиску в настройках.");
        return new VerifiedSearch(engine,secret,()=>{
            store.ForgetSearch(p,engine,deleteKey:false);
            Post(new{type="searchState",search=SearchState()});
        },p.Model,rows=>{
            if(sourceScope!=scope||SearchScope()!=scope)return;
            var fresh=new List<VerifiedSearch.Row>();
            foreach(var r in rows)if(searchSources.Count<25&&searchSources.Add(r.url))fresh.Add(r);
            if(fresh.Count>0)Post(new{type="searchSources",provider=VerifiedSearch.Label(engine),results=fresh});
        });
    }
    async Task OpenSearchSource(JsonElement m){
        var url=m.GetProperty("url").GetString()??"";
        if(sourceScope==""||SearchScope()!=sourceScope||!searchSources.Contains(url)||
           !VerifiedSearch.SourceUrl(url,out var canonical)||url!=canonical)throw new ArgumentException("Источник из текущего поиска недоступен.");
        // System browser gets only a user-selected HTTPS source from the current verified search.
        // Do not open private/special DNS answers; use an official browser, never an embedded remote page.
        var u=new Uri(url);
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(4));
        IPAddress[] answers;
        try{answers=await Dns.GetHostAddressesAsync(u.IdnHost).WaitAsync(cts.Token);}
        catch(Exception ex) when(ex is SocketException or OperationCanceledException){throw new InvalidOperationException("Не удалось проверить публичный адрес источника.");}
        if(sourceScope==""||SearchScope()!=sourceScope||!searchSources.Contains(url)||answers.Length==0||answers.Length>32||
           answers.Any(a=>!VerifiedSearch.PublicAddress(a)))throw new ArgumentException("Источник не имеет проверенного публичного адреса.");
        Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
    }
    async Task SearchAction(string action,JsonElement m){
        var profile=Profile;var provider=m.GetProperty("provider").GetString();
        var native=VerifiedSearch.NativeProvider(profile.Endpoint);
        if(provider=="native")provider=native;
        if(provider!=VerifiedSearch.Brave&&(native==""||provider!=native))throw new ArgumentException("Выберите поисковый сервис.");
        if(action=="searchForget"){store.ForgetSearch(profile,provider);return;}
        if(Providers.Find(profile.Endpoint)?.Cli!=null)throw new ArgumentException("Веб-поиском подписки управляет внешний CLI.");
        var entered=m.TryGetProperty("key",out var field)&&field.ValueKind==JsonValueKind.String?(field.GetString()??"").Trim():"";
        if(provider!=VerifiedSearch.Brave&&entered!="")throw new ArgumentException("Встроенный поиск использует только существующий ключ официального API.");
        var key=provider!=VerifiedSearch.Brave?store.ReadKey(profile.Id,profile.Endpoint):
            entered!=""?entered:store.ReadSearchKey(profile);
        if(string.IsNullOrWhiteSpace(key))throw new ArgumentException("Введите отдельный ключ Brave Search или сохраните ключ модели.");
        using var cts=new CancellationTokenSource();active=cts;
        try{
            async Task<bool> Consent(string title,string details){
                pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
                Post(new{type="review",title,details});
                try{return await pending.Task.WaitAsync(cts.Token);}finally{pending=null;}
            }
            var search=new VerifiedSearch(provider,key,()=>{
                if(store.SearchVerified(profile,provider,key))store.ForgetSearch(profile,provider,deleteKey:false);
                Post(new{type="searchState",search=SearchState()});
            },profile.Model);
            await search.VerifyAsync(Consent,cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            store.ConfirmSearch(profile,provider,key);
        }finally{active=null;}
    }
}
