using Canterlot.Storage;
using Canterlot.Studio;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;

sealed partial class Studio : Form
{
    const string Home = "https://canterlot.invalid/index.html";
    readonly WebView2 browser = new(){ Dock=DockStyle.Fill, DefaultBackgroundColor=Color.FromArgb(13,14,17) };
    readonly DesktopUpdates updates = new();
    readonly StudioStore store = new();
    readonly StudioHost host = new();
    readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);
    readonly string data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Canterlot Studio","Browser");
    string root="", session="default";
    int index;
    CancellationTokenSource? active;
    TaskCompletionSource<bool>? pending;
    bool testing;
    PonyProfile Profile => store.Profiles[index];

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h,int a,ref int v,int s);
    [STAThread] static void Main(){
        var runtime=Path.Combine(AppContext.BaseDirectory,"runtime");
        if(File.Exists(Path.Combine(runtime,"dotnet.exe")))Environment.SetEnvironmentVariable("DOTNET_ROOT_X64",runtime);
        ApplicationConfiguration.Initialize();
        try {Application.Run(new Studio());}
        catch(Exception ex){MessageBox.Show(ex.Message,"Canterlot Studio");}
    }
    Studio(){
        MediaInit();
        Text="Canterlot Studio"; Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        MinimumSize=new Size(880,560);Size=new Size(1350,850);StartPosition=FormStartPosition.CenterScreen;
        BackColor=browser.DefaultBackgroundColor;Controls.Add(browser);
        root=Directory.Exists(store.LastWorkspace)?store.LastWorkspace!:store.ChatWorkspace;
        if(File.Exists(data+".profile") && int.TryParse(File.ReadAllText(data+".profile"),out var i) && i>=0 && i<store.Profiles.Count)index=i;
        session=store.SelectedSession(root,Profile);
        FormClosing+=(_,e)=>{if(updates.Installing){e.Cancel=true;return;}pending?.TrySetResult(false);active?.Cancel();};
        FormClosed+=(_,_)=>updates.Dispose();
    }
    protected override async void OnShown(EventArgs e){
        base.OnShown(e);
        try{
            int dark=1;DwmSetWindowAttribute(Handle,20,ref dark,4);
            var env=await CoreWebView2Environment.CreateAsync(null,data);
            await browser.EnsureCoreWebView2Async(env);
            var web=browser.CoreWebView2;
            web.Settings.IsPasswordAutosaveEnabled=false;
            web.Settings.IsGeneralAutofillEnabled=false;
            web.Settings.AreBrowserAcceleratorKeysEnabled=false;
            web.Settings.AreDevToolsEnabled=false;
            web.Settings.IsStatusBarEnabled=false;
            web.Settings.AreHostObjectsAllowed=false;
            web.SetVirtualHostNameToFolderMapping("canterlot.invalid",Path.Combine(AppContext.BaseDirectory,"assets"),CoreWebView2HostResourceAccessKind.Deny);
            web.NavigationStarting+=(_,a)=>a.Cancel=a.Uri!=Home;
            web.NewWindowRequested+=(_,a)=>a.Handled=true;
            web.PermissionRequested+=(_,a)=>a.State=CoreWebView2PermissionState.Deny;
            web.WebMessageReceived+=Receive;
            web.Navigate(Home);
        }catch(Exception ex){MessageBox.Show("Не удалось запустить WebView2. "+ex.Message,Text);Close();}
    }
    void Post(object message){
        if(!IsDisposed && !browser.IsDisposed && browser.CoreWebView2!=null)browser.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message,json));
    }
    void Sync(){
        var p=Profile;
        var scope=TeamScope();
        var list=store.Sessions(root,p,scope);
        if(!list.Any(x=>x.Id==session))session="default";
        SyncMedia();
        Post(new{type="state",search=SearchState(),profiles=store.Profiles,providers=Providers.All.Select(x=>new{x.Name,x.Address,x.Group,x.Key,x.Cli,installed=x.Cli!=null&&Subscription.Locate(x.Cli)!=null,saved=x.Key&&!string.IsNullOrEmpty(store.ReadKey(p.Id,x.Address))}),index,root,session,sessions=list,
            chatOnly=store.IsChatWorkspace(root),modelConfigured=Ready(p),memory=store.Memory(root,p),
            saved=!string.IsNullOrEmpty(store.ReadKey(p.Id,p.Endpoint)),
            teamIds,teamLead=TeamLead, messages=store.History(root,p,session,scope)});
    }
    bool Ready(PonyProfile p){
        var provider=Providers.Find(p.Endpoint);
        return store.HasConfiguredModel(p)&&(provider?.Key!=true||!string.IsNullOrEmpty(store.ReadKey(p.Id,p.Endpoint)))&&
            (provider?.Cli is not string cli||Subscription.Locate(cli)!=null);
    }
    void MemoryState()=>Post(new{type="memoryState",memory=store.Memory(root,Profile)});
    async void Receive(object? sender,CoreWebView2WebMessageReceivedEventArgs args){
        if(args.Source!=Home)return;
        try{
            using var doc=JsonDocument.Parse(args.WebMessageAsJson);
            var m=doc.RootElement;
            string Get(string k)=>m.TryGetProperty(k,out var v)?v.GetString()?.Trim()??"":"";
            var action=Get("action");
            if(action=="stop"){active?.Cancel();pending?.TrySetResult(false);return;}
            if(action=="confirm"){pending?.TrySetResult(m.GetProperty("yes").GetBoolean());return;}
            if(action=="init"){Sync();updates.Init(Post);return;}
            if(action=="update_check"){await updates.Check(Post,true);return;}
            if(updates.Installing)return;
            if(action=="update_install"){
                if(active!=null||testing||MicBusy){Post(new{type="error",message="Дождитесь окончания текущей задачи перед обновлением."});return;}
                if(await updates.Install(Post,this))Close();
                return;
            }
            if(active!=null||testing){Post(new{type="error",message="Дождитесь завершения текущей операции."});return;}
            if(ReceiveMedia(action,Get))return;
            switch(action){
                case "discoverLocalModels":Post(new {type="localModels",services=await LocalModelDiscovery.DiscoverAsync()});return;
                case "searchVerify":case "searchForget":await SearchAction(action,m);break;
                case "openSearchSource":await OpenSearchSource(m);return;
                case "setTeam":SetTeam(ReadTeamIds(m,allowEmpty:true));break;
                case "chatHome":ResetTeam();root=store.ChatWorkspace;store.LastWorkspace=null;session=store.SelectedSession(root,Profile);break;
                case "open":case "new":
                    if(action=="open"){
                        using var dialog=new FolderBrowserDialog{Description="Открыть проект",UseDescriptionForTitle=true,InitialDirectory=root};
                        if(dialog.ShowDialog(this)!=DialogResult.OK){Post(new{type="cancel"});return;}
                        ResetTeam();store.LastWorkspace=root=dialog.SelectedPath;session=store.SelectedSession(root,Profile);
                    }
                    if(action=="new" && store.History(root,Profile,session,TeamScope()).Count>0){
                        var chat=new ChatSession(Guid.NewGuid().ToString("N"),"Новый чат");
                        store.SaveSession(root,Profile,chat,TeamScope());session=chat.Id;store.SelectSession(root,Profile,session,TeamScope());
                    }
                    break;
                case "select":store.SelectSession(root,Profile,Get("session"),TeamScope());session=Get("session");break;
                case "profile":
                    int id=m.GetProperty("index").GetInt32();
                    if(id<0||id>=store.Profiles.Count)return;
                    ResetTeam();index=id;session=store.SelectedSession(root,Profile);File.WriteAllText(data+".profile",id.ToString());break;
                case "login":
                    var cli=Providers.Find(Get("endpoint"))?.Cli??throw new ArgumentException("Выберите подписку.");
                    Subscription.Login(cli);
                    Post(new{type="login"});return;
                case "models":case "save":
                    var address=Get("endpoint").TrimEnd('/');
                    if(!Uri.TryCreate(address,UriKind.Absolute,out var uri)||uri.UserInfo!=""||uri.Query!=""||uri.Fragment!=""||
                        !(uri.Scheme=="https"||uri.Scheme=="http"&&uri.Host is "localhost" or "127.0.0.1" or "[::1]"))
                        throw new ArgumentException("Укажите HTTPS или адрес локального сервера.");
                    var p=Profile;
                    var key=Get("key");
                    if(key.Length>1280||key.Any(char.IsControl))throw new ArgumentException("Проверьте формат API-ключа.");
                    address=uri.AbsoluteUri.TrimEnd('/');
                    var provider=Providers.Find(address);
                    var effective=key.Length==0?store.ReadKey(p.Id,address)??"":key;
                    if(action=="models"){
                        if(provider?.Cli!=null)throw new ArgumentException("Модель выбирается в CLI.");
                        testing=true;
                        try{Post(new{type="models",ids=await Providers.Models(address,effective)});}
                        finally{testing=false;}
                        return;
                    }
                    Providers.RequireKey(provider,effective,false);
                    if(provider?.Cli!=null){
                        if(Subscription.Locate(provider.Cli)==null)throw new ArgumentException("Установите CLI и перезапустите Canterlot.");
                        key="";
                    }
                    var updated=p with{Endpoint=address,Model=provider?.Name!=null&&provider.Cli!=null?provider.Name:Get("model")};
                    store.UpdateProfile(updated);
                    if(key!="")store.SaveKey(p.Id,key,Profile.Endpoint);
                    store.MarkConfigured(updated);if(updated!=p){ResetTeam();session=store.SelectedSession(root,updated);}
                    break;
                case "forget":store.ForgetKey(Profile.Id,Get("endpoint"));break;
                case "memorySave":store.ConfigureMemory(root,Profile,m.GetProperty("enabled").GetBoolean(),m.GetProperty("recall").GetBoolean(),Get("personalization"));MemoryState();return;
                case "memoryPut":store.PutMemory(root,Profile,Get("id"),Get("text"));MemoryState();return;
                case "memoryDelete":store.DeleteMemory(root,Profile,Get("id"));MemoryState();return;
                case "send":
                    if(!Ready(Profile)){Post(new{type="needsModel"});return;}
                    var requested=m.TryGetProperty("teamIds",out _)?ReadTeamIds(m,allowEmpty:false):Array.Empty<string>();
                    if(!requested.SequenceEqual(teamIds,StringComparer.Ordinal))throw new ArgumentException("Состав команды изменился. Проверьте выбор участников и попробуйте снова.");
                    bool web=m.GetProperty("web").GetBoolean(), recall=m.TryGetProperty("recall",out var r)&&r.ValueKind==JsonValueKind.True;
                    if(teamIds.Length>0){await SendTeamTurn(Get("text"),web,recall);break;}
                    if(!await SendTurn(Get("text"),web,recall))return;break;
                default:return;
            }
            Sync();
        }catch(OperationCanceledException){Post(new{type="error",message="Запрос остановлен или истекло время ожидания."});}
        catch(Exception ex){
            Post(new{type="error",message=ex switch {
                System.ComponentModel.Win32Exception=>"Не удалось запустить CLI. Проверьте установку приложения.",
                HttpRequestException=>"Сервер недоступен. Запустите локальный сервер или проверьте адрес API.",
                ArgumentException or InvalidOperationException=>ex.Message,
                JsonException or KeyNotFoundException=>"Сервер не вернул список моделей OpenAI. Можно ввести ID вручную.",
                _=>"Не удалось выполнить запрос. Проверьте подключение, модель и доступ к проекту."}});
        }
    }
    async Task<bool> ReviewTurn(string title,string details,CancellationToken cancel){
        cancel.ThrowIfCancellationRequested();
        pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(new{type="review",title,details});
        try{return await pending.Task.WaitAsync(cancel);}finally{pending=null;}
    }
    async Task<bool> SendTurn(string text,bool web,bool recall=false){
        if(MicBusy)throw new ArgumentException("Остановите диктовку и проверьте текст перед отправкой.");
        if(text.Length is 0 or >24000)throw new ArgumentException("Введите до 24 000 символов.");
        var p=Profile;
        var stage=store.IsChatWorkspace(root)?"chat":"single";
        using var cts=new CancellationTokenSource();
        active=cts;
        try{
            Task<bool> Review(string title,string details)=>ReviewTurn(title,details,cts.Token);
            var prior=store.Recall(root,p,session,text,recall);
            if(prior.Count>0&&!await Review("Передать фрагменты прошлого чата?",p.Name+" · "+p.Model+" · "+p.Endpoint+"\n\n"+StudioStore.RenderExcerpts(prior)))prior=[];
            var input=store.Input(root,p,session,text,prior);
            var providerText=input.Text;
            var history=input.History;
            string result;
            var media=await composerFiles.PrepareAsync(providerText,p.Endpoint,p.Model,store.ReadKey(p.Id,p.Endpoint),Review,cts.Token);
            if(composerFiles.HasItems){composerFiles.Clear();PostChips();}
            var provider=Providers.Find(p.Endpoint);
            var verifiedSearch=SearchForTurn(web);
            if(provider?.Cli is string cli){
                if(web)throw new ArgumentException("Проверенный веб-поиск в режиме подписки недоступен.");
                var path=Subscription.Locate(cli)??throw new ArgumentException($"Не найден {cli}.exe");
                var detail=$"{path}\n\nПапка: {root}\n\nCLI получит запрос и недавнюю историю этого чата. Он может читать файлы проекта. Действуют настройки и лимиты внешнего CLI. Подтверждения инструментов Canterlot не применяются."+
                    (cli=="copilot"?" Текст запроса будет виден в аргументах процесса.":"");
                if(!await Review("Передать задачу в "+provider.Name+"?",detail))throw new ArgumentException("Передача отменена.");
                Post(new{type="event",kind="status",value="Ожидаю ответ · "+provider.Name});
                result=await Subscription.Run(cli,root,p.Id,p.Prompt,history.Select(h=>(h.Role,h.Text)),media.Prompt,cts.Token);
            }else{
            Providers.RequireKey(provider,store.ReadKey(p.Id,p.Endpoint)??"",false);
            result=await host.RunAsync(root,p.Endpoint,p.Model,store.ReadKey(p.Id,p.Endpoint),p.Id,media.Prompt,
                history.Select(h=>(h.Role,h.Text)).ToArray(),Review,(kind,value)=>Post(new{type="event",kind,value}),cts.Token,stage,web,search:verifiedSearch,picture:media.Picture);
            }
            bool first=store.History(root,p,session).Count==0;
            store.AppendTurn(root,p,session,text,result);
            if(first){
                string title=string.Join(" ",text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
                store.SaveSession(root,p,new ChatSession(session,title[..Math.Min(72,title.Length)]));
            }
            return true;
        }finally{active=null;}
    }
}
