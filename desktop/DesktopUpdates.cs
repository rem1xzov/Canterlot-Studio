using Canterlot.Update;
using System.Net;


// Owns the lifetime of the user-visible update state. A WebView message may request a
// check/install, but may never supply a release, address, destination or process to launch.
sealed partial class DesktopUpdates : IDisposable
{
    readonly HttpClient http=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseDefaultCredentials=false,AutomaticDecompression=DecompressionMethods.None}){Timeout=TimeSpan.FromMinutes(2)};
    readonly CancellationTokenSource lifetime=new();
    readonly string current=typeof(DesktopUpdates).Assembly.GetName().Version!.ToString(3);
    UpdateOffer? offered;
    DateTime checkedAt;
    bool checking;
    public bool Installing {get; private set;}
    string status="idle",message="";
    void Emit(Action<object> post)=>post(new{type="update",status,current,version=offered?.Version??"",message});
    System.Windows.Forms.Timer? timer;
    public void Init(Action<object> post){
        PortableUpdater.SignalReady();
        if(status!="idle")Emit(post);
        if(timer==null){
            timer=new System.Windows.Forms.Timer{Interval=15*60*1000};
            timer.Tick+=(sender,args)=>{_=Check(post,false);};timer.Start();
        }
        _=Check(post,false);
    }
    public async Task Check(Action<object> post,bool manual)
    {
        if(checking || Installing || lifetime.IsCancellationRequested || !manual && DateTime.UtcNow-checkedAt<TimeSpan.FromHours(4))return;
        checking=true;checkedAt=DateTime.UtcNow;status="checking";message="";Emit(post);
        try{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);timeout.CancelAfter(TimeSpan.FromSeconds(15));
            offered=await new ReleaseFeed(http).Latest(current,timeout.Token,portable:true);
            status=offered is null?"current":"available";
        }catch(Exception){status=offered!=null?"available":"error";message="Не удалось проверить GitHub. Проверьте подключение и повторите.";}
        finally{checking=false;if(!lifetime.IsCancellationRequested)Emit(post);}
    }
    public async Task<bool> Install(Action<object> post,IWin32Window owner)
    {
        if(offered==null || checking || Installing || lifetime.IsCancellationRequested)return false;
        Installing=true;redirected=false;status="installing";message="Проверяю исходный EXE…";Emit(post);
        try{
            var context=PortableLauncherPath.Current(current);
            var selected=ChooseLauncher(owner,context);
            if(redirected)return true;
            if(selected==null){status="available";message="Обновление отменено. Исходный EXE не изменён.";return false;}
            var updater=PortableUpdater.Create(http,current,context,selected);
            status="installing";message="Загружаю и проверяю обновление…";Emit(post);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);timeout.CancelAfter(TimeSpan.FromMinutes(10));
            await updater.Install(offered,timeout.Token);return true;
        }catch(Exception e){
            status="available";message=e switch{
                InvalidDataException or InvalidOperationException=>e.Message,
                BadImageFormatException or FileNotFoundException or DirectoryNotFoundException=>"Не найден подходящий переносной EXE. Выберите исходный скачанный файл текущей версии; ничего не заменено.",
                UnauthorizedAccessException=>"Нет прав на замену EXE. Переместите Canterlot-Studio.exe в свою папку и запустите оттуда.",
                IOException when e.Message.StartsWith("Новая версия")||e.Message.StartsWith("Не удалось вернуть")=>e.Message,
                _=>"Обновление не завершилось. Проверьте сеть и доступ на запись в папку EXE, затем повторите."};
            return false;
        }finally{Installing=false;if(status=="available" && !lifetime.IsCancellationRequested)Emit(post);}
    }
    public void Dispose(){timer?.Stop();timer?.Dispose();lifetime.Cancel();http.Dispose();}
}
