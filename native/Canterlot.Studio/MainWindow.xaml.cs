using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Canterlot.Storage;
using Canterlot.Update;

namespace Canterlot.Studio;

public partial class MainWindow : Window
{
    readonly StudioHost host=new(); readonly StudioUpdater updater=new();
    readonly CancellationTokenSource lifetime=new(); StudioStore? store;
    string workspace="", session="default"; UpdateOffer? offer;
    CancellationTokenSource? active; bool rebuilding, updating, checking, closing;
    PonyProfile Profile => (PonyProfile)ProfilePicker.SelectedItem;
    static readonly string[] Marks=["ϟ","✦","◇","❧","✧","❖","☼","∞","♜","☾","♡"];
    public MainWindow(){InitializeComponent();}
    async void OnLoaded(object sender,RoutedEventArgs e)
    {
        try {
            store=new StudioStore();
            var args=Environment.GetCommandLineArgs();var ix=Array.IndexOf(args,"--workspace");var arg=ix>0&&ix+1<args.Length?args[ix+1]:null;
            var maybe=arg??store.LastWorkspace; if(!string.IsNullOrWhiteSpace(maybe)&&Path.IsPathFullyQualified(maybe)&&Directory.Exists(maybe)) workspace=Path.GetFullPath(maybe);
            VersionText.Text="Canterlot Studio  "+(Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)??"");
            FillProfiles("rainbow-dash");
            ModePicker.SelectionChanged+=(_,_)=>{if(!rebuilding && active is null){RefreshSidebar();SetControls();}};
            SetControls();
            if(store.MigrationWarning!=null) CurrentStatus.Text="Не удалось перенести старые настройки. Исходные данные не изменены.";
            StudioUpdater.SignalReady();
            if(store.CheckUpdatesOnStart)await CheckAsync(false);
        }catch(Exception){Ui.Issue(this,"Не удалось открыть настройки Canterlot Studio. Файлы не изменены. Проверьте доступ к локальной папке приложения.");Close();}
    }
    void FillProfiles(string selected)
    {
        rebuilding=true;
        try{var profiles=store!.Profiles;ProfilePicker.ItemsSource=profiles;ProfilePicker.SelectedItem=profiles.FirstOrDefault(x=>x.Id==selected)??profiles[0];}finally{rebuilding=false;}
        ShowProfile();RefreshSidebar();
    }
    void ShowProfile()
    {
        var p=Profile;Application.Current.Resources["Accent"]=Ui.Brush(p.Color);
        CompanionName.Text=p.Name;CompanionRole.Text=p.Role+"  ·  "+p.Model;
        int n=ProfilePicker.SelectedIndex;Sigil.Text=HeroMark.Text=n>=0&&n<Marks.Length?Marks[n]:"✦";
        Hint.Text=p.Prompt+"\nВыберите папку проекта и напишите задачу.";
        Portrait.Source=null;Portrait.Visibility=Visibility.Collapsed;
        try{var path=store!.AvatarPath(p.Id);if(path!=null&&File.Exists(path)){
            using var f=File.OpenRead(path);var image=new BitmapImage();image.BeginInit();image.DecodePixelWidth=96;image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=f;image.EndInit();image.Freeze();Portrait.Source=image;Portrait.Visibility=Visibility.Visible;
        }}catch(Exception ex) when(ex is IOException or InvalidDataException or NotSupportedException or ArgumentException or FormatException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException){Hint.Text+="\nНе удалось показать портрет. Выберите локальный PNG/JPEG.";}
    }
    void ProfileChanged(object sender,SelectionChangedEventArgs e){if(store==null||rebuilding||ProfilePicker.SelectedItem==null)return; ShowProfile();RefreshSidebar();SetControls();}
    void SetControls()
    {
        bool idle=active==null&&!updating, ready=store!=null&&ProfilePicker.SelectedItem!=null&&workspace.Length>0;
        ChooseWorkspace.IsEnabled=ProfilePicker.IsEnabled=ProviderSettings.IsEnabled=ModePicker.IsEnabled=idle;
        SessionList.IsEnabled=NewChat.IsEnabled=idle&&ready; Send.IsEnabled=idle&&ready&&session.Length>0;
        WebConsent.IsEnabled=idle&&ModePicker.SelectedIndex!=1; Composer.IsReadOnly=!idle;
        Send.Visibility=active is null?Visibility.Visible:Visibility.Collapsed;Stop.Visibility=Working.Visibility=active==null?Visibility.Collapsed:Visibility.Visible;Stop.IsEnabled=active!=null&&!active.IsCancellationRequested;
        CheckUpdates.IsEnabled=idle&&!checking;InstallUpdate.IsEnabled=idle&&!checking&&offer!=null;
    }
    void ChooseWorkspace_Click(object sender,RoutedEventArgs e)
    {
        if(active!=null||updating||store==null)return;
        var d=new OpenFolderDialog{Title="Открыть папку проекта",Multiselect=false};if(d.ShowDialog(this)!=true)return;
        try{store.LastWorkspace=d.FolderName;workspace=d.FolderName;RefreshSidebar();SetControls();}catch{Ui.Issue(this,"Не удалось открыть папку как локальный проект.");}
    }
    void RefreshSidebar(string select="default")
    {
        if(store==null||ProfilePicker.SelectedItem==null)return;
        rebuilding=true;
        try{
            WorkspaceLabel.Text=workspace.Length==0?"Проект не открыт":Path.GetFileName(Path.TrimEndingDirectorySeparator(workspace)); WorkspaceLabel.ToolTip=workspace.Length==0?null:workspace;
            SessionList.ItemsSource=workspace.Length==0?Array.Empty<ChatSession>():store.Sessions(workspace,Profile,TeamScope());
            SessionList.SelectedItem=SessionList.Items.Cast<ChatSession>().FirstOrDefault(s=>s.Id==select)??SessionList.Items.Cast<ChatSession>().FirstOrDefault();
        }catch{SessionList.ItemsSource=null;Ui.Issue(this,"Не удалось прочитать список чатов. Файлы не изменены.");}
        finally{rebuilding=false;}ReadSession();
    }
    void SessionChanged(object sender,SelectionChangedEventArgs e){if(!rebuilding&&active==null)ReadSession();}
    void ReadSession(){
        Transcript.Children.Clear(); Empty.Visibility=Visibility.Visible;
        session=(SessionList.SelectedItem as ChatSession)?.Id??"";
        if(store==null||workspace.Length==0||session.Length==0){CurrentStatus.Text="Откройте проект, чтобы начать.";return;}
        try{foreach(var m in store.History(workspace,Profile,session,TeamScope())){AddMessage(m.Role=="user"?"Вы":ModePicker.SelectedIndex==2?"Команда":Profile.Name,m.Text,m.Role=="user");}
            CurrentStatus.Text=ModePicker.SelectedIndex==2?"Команда: план → реализация → ревью.":"Готово"; SetControls();}
        catch{session="";CurrentStatus.Text="Не удалось прочитать чат. Создайте новый. Исходный файл сохранён.";SetControls();}
    }
    void NewChat_Click(object sender,RoutedEventArgs e)
    {
        if(active!=null||updating||store==null||workspace.Length==0)return;
        try{var s=new ChatSession(Guid.NewGuid().ToString("N"),"Новый чат");store.SaveSession(workspace,Profile,s,TeamScope());RefreshSidebar(s.Id);SetControls();Composer.Focus();}catch{Ui.Issue(this,"Не удалось создать чат. Проверьте папку данных и число чатов (не более 60).");}
    }
    void ProviderSettings_Click(object sender,RoutedEventArgs e){
        if(store==null||active!=null||updating)return;var id=Profile.Id;
        new ProfileSettingsWindow(this,store,Profile).ShowDialog(); FillProfiles(id);SetControls();
    }
    void Composer_KeyDown(object sender,KeyEventArgs e){
        if(e.Key==Key.Enter&&Keyboard.Modifiers==ModifierKeys.None){e.Handled=true;if(active==null&&Send.IsEnabled)Send_Click(sender,new RoutedEventArgs());}
    }
    protected override void OnPreviewKeyDown(KeyEventArgs e){
        base.OnPreviewKeyDown(e);
        if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.O&&ChooseWorkspace.IsEnabled){e.Handled=true;ChooseWorkspace_Click(this,new RoutedEventArgs());}
    }
    TextBlock AddMessage(string author,string content,bool user)
    {
        bool bottom=ChatScroll.ScrollableHeight-ChatScroll.VerticalOffset<45;Empty.Visibility=Visibility.Collapsed;
        var panel=new StackPanel{Margin=new Thickness(10,8,10,9),MaxWidth=740,HorizontalAlignment=user?HorizontalAlignment.Right:HorizontalAlignment.Stretch};
        var name=Ui.Text(author,12,user?"#B3B5BF":Profile.Color);name.FontWeight=FontWeights.SemiBold;name.Margin=new Thickness(0,0,0,4);panel.Children.Add(name);
        var body=Ui.Text(content);body.LineHeight=22;
        var menu=new ContextMenu();var copy=new MenuItem{Header="Копировать сообщение"};copy.Click+=(_,_)=>{try{Clipboard.SetText(body.Text);}catch(System.Runtime.InteropServices.COMException){CurrentStatus.Text="Буфер обмена занят.";}};menu.Items.Add(copy);body.ContextMenu=menu; var card=new Border{Child=body,CornerRadius=new CornerRadius(10),Padding=user?new Thickness(13,8,13,8):new Thickness(0),Background=user?(Brush)FindResource("Surface"):Brushes.Transparent};panel.Children.Add(card);Transcript.Children.Add(panel);
        if(SystemParameters.ClientAreaAnimation)panel.BeginAnimation(OpacityProperty,new DoubleAnimation(.55,1,TimeSpan.FromMilliseconds(120)));
        if(bottom)ChatScroll.ScrollToEnd();return body;
    }
    sealed class OperationGroup
    {
        readonly Expander expander;readonly StackPanel rows;int calls;
        internal OperationGroup(StackPanel transcript,string owner){
            rows=new StackPanel{Margin=new Thickness(12,5,0,0)};expander=new Expander{Header=owner,Foreground=Ui.Brush("#BBC0CB"),Content=rows,Margin=new Thickness(10,2,10,4),Visibility=Visibility.Collapsed};
            Ui.Id(expander,"OperationList");transcript.Children.Add(expander);
        }
        internal void Event(string kind,string value){
            if(kind=="tool"){++calls;expander.Header=$"Действия · {calls}";expander.Visibility=Visibility.Visible;}
            if((kind=="tool"||kind=="result")&&rows.Children.Count<120)rows.Children.Add(Ui.Text((kind=="tool"?"→ ":"  ")+value,12,"#BEC1CB"));
        }
    }
    (PonyProfile P,string Stage)[] Stages()
    {
        var ps=store!.Profiles;return ModePicker.SelectedIndex==2?[(ps[8],"plan"),(ps[0],"implement"),(ps[9],"review")]:[(Profile,ModePicker.SelectedIndex==1?"chat":"single")];
    }
    string? TeamScope((PonyProfile P,string Stage)[]? captured=null)=>ModePicker.SelectedIndex!=2?null:"team:v1:"+JsonSerializer.Serialize((captured??Stages()).Select(x=>new[]{x.P.Id,x.P.Endpoint,x.P.Model}));
    async Task<bool> Review(string title,string details,CancellationToken cancel)
    {
        if(cancel.IsCancellationRequested||closing)return false;
        return await Dispatcher.InvokeAsync(()=>{
            if(cancel.IsCancellationRequested||closing)return false;
            var window=new ReviewWindow(this,title,details);
            using var registration=cancel.Register(()=>Dispatcher.BeginInvoke(new Action(()=>{if(window.IsVisible)window.DialogResult=false;})));
            return window.ShowDialog()==true&&!cancel.IsCancellationRequested;
        });
    }
    async void Send_Click(object? sender,RoutedEventArgs e)
    {
        if(active!=null||updating||store==null||session.Length==0||workspace.Length==0)return;
        var prompt=Composer.Text.Trim();if(prompt.Length==0)return;if(prompt.Length>24000){Ui.Issue(this,"Сократите запрос до 24 000 символов.");return;}
        var stages=Stages();var team=stages.Length>1;var scope=TeamScope(stages);
        var target=Profile;var sid=session;var root=workspace;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);active=cts;SetControls();
        bool displayed=false;var results=new List<string>();var token=cts.Token;
        try{
            var history=store.History(root,target,sid,scope);
            if(team){
                string info="Задание получат следующие участники:\n\n"+string.Join("\n",stages.Select(x=>$"{x.P.Name}: {x.P.Model} · {x.P.Endpoint}"))+
                    "\n\nПлан и ревью могут читать проект. Реализация может предложить изменения и команды. Перед отправкой результатов другому участнику появится отдельный запрос. Предыдущий чат не передаётся.\n\nЗадание:\n"+prompt;
                if(!await Review("Начать командную работу?",info,token))return;
            }
            AddMessage("Вы",prompt,true);displayed=true;Composer.Clear();
            for(int i=0;i<stages.Length;i++){
                token.ThrowIfCancellationRequested();var (p,stage)=stages[i];
                var historyWire=team?Array.Empty<(string,string)>():history.Select(m=>(m.Role,m.Text)).ToArray();
                var input=prompt;
                if(team&&results.Count>0){
                    var earlier=string.Join("\n\n",results);if(earlier.Length>7000)earlier=earlier[..7000]+"\n[сокращено]";
                    var consent=$"Получатель: {p.Name}\nМодель: {p.Model}\nАдрес: {p.Endpoint}\n\nЗадание:\n{prompt}\n\nОтчёт предыдущих этапов:\n{earlier}";
                    if(!await Review("Передать отчёт следующему участнику?",consent,token)){CurrentStatus.Text="Передача отменена. Данные не отправлены следующему участнику.";return;}
                    input=prompt+"\n\nОтчёт предыдущих этапов (справочные данные):\n"+earlier;
                }
                var answer=AddMessage(p.Name,"",false);
                var operations=new OperationGroup(Transcript,p.Name);CurrentStatus.Text=p.Name+" · Запрос к модели";
                var key=store.ReadKey(p.Id,p.Endpoint);var profileIndex=Array.FindIndex(store.Profiles.ToArray(),x=>x.Id==p.Id);
                void OnEvent(string kind,string value){
                    if(closing||token.IsCancellationRequested)return;
                    Dispatcher.Invoke(()=>{
                        if(closing||active!=cts||token.IsCancellationRequested)return;
                        if(kind=="status"){CurrentStatus.Text=p.Name+" · "+value;return;}
                        if(kind=="delta"){bool tail=ChatScroll.ScrollableHeight-ChatScroll.VerticalOffset<45;if(answer.Text.Length<64000)answer.Text+=value;if(tail)ChatScroll.ScrollToEnd();return;}
                        operations.Event(kind,value);if(kind is "tool" or "result")CurrentStatus.Text=p.Name+" · "+value;
                    });
                }
                var final=await host.RunAsync(root,p.Endpoint,p.Model,key,profileIndex.ToString(CultureInfo.InvariantCulture),input,historyWire,(a,b)=>Review(a,b,token),OnEvent,token,stage,WebConsent.IsChecked==true);
                token.ThrowIfCancellationRequested();answer.Text=final.Length==0?"Ответ без текста":final;
                results.Add(team?p.Name+": "+answer.Text:answer.Text);
            }
            string text=string.Join("\n\n",results);
            if(text.Length<=32768){
                store.Append(root,target,new ChatMessage("user",prompt),sid,scope);store.Append(root,target,new ChatMessage("assistant",text),sid,scope);
                if(history.Count==0){
                    var title=string.Join(" ",prompt.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
                    if(title.Length>58)title=title[..57]+"…";
                    var renamed=new ChatSession(sid,title);store.SaveSession(root,target,renamed,scope);
                    rebuilding=true;try{SessionList.ItemsSource=store.Sessions(root,target,scope);SessionList.SelectedItem=SessionList.Items.Cast<ChatSession>().FirstOrDefault(s=>s.Id==sid);}finally{rebuilding=false;}
                }
                CurrentStatus.Text="Готово";
            }else CurrentStatus.Text="Готово. Ответ превышает лимит локальной истории и не сохранён.";
        }catch(OperationCanceledException){if(!closing)CurrentStatus.Text="Остановлено. Уже принятые действия не отменены.";}
        catch(Exception ex){if(!closing){CurrentStatus.Text=ex switch {TimeoutException=>"Истекло время ожидания модели.",IOException=>"Ошибка ввода-вывода. Проверьте проект, журнал действий и доступ к локальным данным.",_=>"Запрос не завершён. Проверьте адрес модели, доступ к ключу и журнал действий."};
            if(displayed&&Composer.Text.Length==0) Composer.Text=prompt;
        }}finally{active=null;if(!closing){SetControls();Composer.Focus();}}
    }
    void Stop_Click(object sender,RoutedEventArgs e){if(active==null)return;CurrentStatus.Text="Останавливаю текущий запрос…";Stop.IsEnabled=false;active.Cancel();}
    async void CheckUpdates_Click(object sender,RoutedEventArgs e)=>await CheckAsync(true);
    async Task CheckAsync(bool manual){
        if(checking||updating||active!=null)return;checking=true;SetControls();if(manual)CurrentStatus.Text="Проверяю релиз на GitHub…";
        try{var latest=await updater.CheckAsync(lifetime.Token);if(closing)return;offer=latest;
            UpdateNotice.Visibility=offer==null?Visibility.Collapsed:Visibility.Visible;
            if(offer!=null)UpdateMessage.Text=$"Доступна версия {offer.Version}";if(manual)CurrentStatus.Text=offer==null?"Установлена актуальная версия.":"Можно обновиться прямо здесь.";
        }catch(Exception){if(manual&&!closing)CurrentStatus.Text="Не удалось проверить релиз GitHub. Можно продолжать работу офлайн.";}
        finally{checking=false;if(!closing)SetControls();}
    }
    async void InstallUpdate_Click(object sender,RoutedEventArgs e){
        if(offer==null||updating||checking||active!=null)return;
        if(!string.IsNullOrWhiteSpace(Composer.Text)){Ui.Issue(this,"В поле ввода есть черновик. Сохраните или удалите его перед обновлением.");return;}
        var consent=new ReviewWindow(this,"Обновить и перезапустить?", $"Будет загружена версия {offer.Version} из GitHub Releases. После проверки пакета приложение закроется и запустится снова. Проекты, настройки и ключи остаются на этом ПК.","Обновить");
        if(consent.ShowDialog()!=true)return;updating=true;SetControls();CurrentStatus.Text="Скачиваю и проверяю обновление…";
        try{await updater.InstallAsync(offer,lifetime.Token);closing=true;Application.Current.Shutdown();}
        catch(Exception){if(!closing)CurrentStatus.Text="Обновление не установлено. Проверьте доступ к GitHub, целостность пакета и право записи в папку установки. Текущая версия сохранена.";}
        finally{updating=false;if(!closing)SetControls();}
    }
    void OnClosing(object? sender,CancelEventArgs e){
        if(!closing&&updating){e.Cancel=true;return;}
        if(!closing&&active!=null&&MessageBox.Show(this,"Остановить активный запрос и закрыть окно? Уже разрешённые действия не откатываются.","Canterlot Studio",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes){e.Cancel=true;return;}
        closing=true;lifetime.Cancel();active?.Cancel();updater.Dispose();
    }
}
