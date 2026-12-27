using Canterlot.Storage;
using Canterlot.Studio;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;

sealed class Studio : Form
{
    const string Home = "https://canterlot.invalid/index.html";
    readonly WebView2 browser = new(){ Dock=DockStyle.Fill, DefaultBackgroundColor=Color.FromArgb(13,14,17) };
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
        Text="Canterlot Studio"; Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        MinimumSize=new Size(880,560);Size=new Size(1350,850);StartPosition=FormStartPosition.CenterScreen;
        BackColor=browser.DefaultBackgroundColor;Controls.Add(browser);
        if(Directory.Exists(store.LastWorkspace))root=store.LastWorkspace!;
        if(File.Exists(data+".profile") && int.TryParse(File.ReadAllText(data+".profile"),out var i) && i>=0 && i<store.Profiles.Count)index=i;
        FormClosing+=(_,_)=>{pending?.TrySetResult(false);active?.Cancel();};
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
        if(!IsDisposed && !browser.IsDisposed)browser.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message,json));
    }
    void Sync(){
        var p=Profile;
        var list=root==""?Array.Empty<ChatSession>():store.Sessions(root,p);
        if(!list.Any(x=>x.Id==session))session="default";
        Post(new{type="state",profiles=store.Profiles,providers=Providers.All.Select(x=>new{x.Name,x.Address,x.Group,x.Key,x.Cli,installed=x.Cli!=null&&Subscription.Locate(x.Cli)!=null,saved=x.Key&&!string.IsNullOrEmpty(store.ReadKey(p.Id,x.Address))}),index,root,session,sessions=list,
            saved=!string.IsNullOrEmpty(store.ReadKey(p.Id,p.Endpoint)),
            messages=root==""?Array.Empty<ChatMessage>():store.History(root,p,session)});
    }
    async void Receive(object? sender,CoreWebView2WebMessageReceivedEventArgs args){
        if(args.Source!=Home)return;
        try{
            using var doc=JsonDocument.Parse(args.WebMessageAsJson);
            var m=doc.RootElement;
            string Get(string k)=>m.TryGetProperty(k,out var v)?v.GetString()?.Trim()??"":"";
            var action=Get("action");
            if(action=="stop"){active?.Cancel();pending?.TrySetResult(false);return;}
            if(action=="confirm"){pending?.TrySetResult(m.GetProperty("yes").GetBoolean());return;}
            if(active!=null||testing)return;
            switch(action){
                case "open":case "new":
                    if(action=="open"||root==""){
                        using var dialog=new FolderBrowserDialog{Description="Открыть проект",UseDescriptionForTitle=true,InitialDirectory=root};
                        if(dialog.ShowDialog(this)!=DialogResult.OK){Post(new{type="cancel"});return;}
                        store.LastWorkspace=root=dialog.SelectedPath;session="default";
                    }
                    if(action=="new" && store.History(root,Profile,session).Count>0){
                        var chat=new ChatSession(Guid.NewGuid().ToString("N"),"Новый чат");
                        store.SaveSession(root,Profile,chat);session=chat.Id;
                    }
                    break;
                case "select":session=Get("session");break;
                case "profile":
                    int id=m.GetProperty("index").GetInt32();
                    if(id<0||id>=store.Profiles.Count)return;
                    index=id;session="default";File.WriteAllText(data+".profile",id.ToString());break;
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
                    if(updated!=p)session="default";
                    break;
                case "forget":store.ForgetKey(Profile.Id,Get("endpoint"));break;
                case "send":
                    if(root=="")throw new ArgumentException("Выберите папку проекта.");
                    if(!await SendTurn(Get("text"),m.GetProperty("web").GetBoolean()))return;break;
                case "init":break;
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
    async Task<bool> SendTurn(string text,bool web){
        if(text.Length is 0 or >24000)throw new ArgumentException("Введите до 24 000 символов.");
        var p=Profile;
        var history=store.History(root,p,session);
        using var cts=new CancellationTokenSource();
        active=cts;
        try{
            async Task<bool> Review(string title,string details){
                pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
                Post(new{type="review",title,details});
                try{return await pending.Task.WaitAsync(cts.Token);}finally{pending=null;}
            }
            string result;
            var provider=Providers.Find(p.Endpoint);
            if(provider?.Cli is string cli){
                var path=Subscription.Locate(cli)??throw new ArgumentException($"Не найден {cli}.exe");
                var detail=$"{path}\n\nПапка: {root}\n\nCLI получит запрос и недавнюю историю этого чата. Он может читать файлы проекта. Действуют настройки и лимиты внешнего CLI. Подтверждения инструментов Canterlot не применяются."+
                    (cli=="copilot"?" Текст запроса будет виден в аргументах процесса.":"");
                if(!await Review("Передать задачу в "+provider.Name+"?",detail))throw new ArgumentException("Передача отменена.");
                Post(new{type="event",kind="status",value="Ожидаю ответ · "+provider.Name});
                var prior=string.Join("\n",history.TakeLast(8).Select(h=>h.Role+": "+h.Text));
                var budget=Math.Max(0,25000-text.Length);
                if(prior.Length>budget)prior=prior[^budget..];
                result=await Subscription.Run(cli,root,p.Prompt+"\nИстория диалога:\n"+prior+"\nЗапрос пользователя:\n"+text,cts.Token);
            }else{
            Providers.RequireKey(provider,store.ReadKey(p.Id,p.Endpoint)??"",false);
            result=await host.RunAsync(root,p.Endpoint,p.Model,store.ReadKey(p.Id,p.Endpoint),index.ToString(),text,
                history.Select(h=>(h.Role,h.Text)).ToArray(),Review,(kind,value)=>Post(new{type="event",kind,value}),cts.Token,"single",web);
            }
            if(result.Length>32768){
                Post(new{type="long",result});
                return false;
            }
            store.Append(root,p,new ChatMessage("user",text),session);
            store.Append(root,p,new ChatMessage("assistant",result),session);
            if(history.Count==0){
                string title=string.Join(" ",text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
                store.SaveSession(root,p,new ChatSession(session,title[..Math.Min(72,title.Length)]));
            }
            return true;
        }finally{active=null;}
    }
}
