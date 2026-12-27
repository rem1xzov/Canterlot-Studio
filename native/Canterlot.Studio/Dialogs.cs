using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Canterlot.Storage;
namespace Canterlot.Studio;

internal static class Ui
{
    internal static SolidColorBrush Brush(string color) => new((Color)ColorConverter.ConvertFromString(color));
    internal static TextBlock Text(string text, double size=14, string color="#EEEEF0") => new() { Text=text, FontSize=size, TextWrapping=TextWrapping.Wrap, Foreground=Brush(color) };
    internal static void Id(DependencyObject target, string value) => AutomationProperties.SetAutomationId(target,value);
    internal static Button Button(string label, string id, RoutedEventHandler action) { var b=new Button{Content=label, Margin=new Thickness(5,0,0,0)}; Id(b,id); b.Click+=action; return b; }
    internal static void Issue(Window owner,string message) => MessageBox.Show(owner,message,"Canterlot Studio",MessageBoxButton.OK,MessageBoxImage.Warning);
}
internal sealed class ReviewWindow : Window
{
    internal ReviewWindow(Window owner,string title,string details,string allow="Разрешить")
    {
        Owner=owner;Style=(Style)FindResource(typeof(Window)); Title="Проверка действия"; Width=690; Height=470; MinWidth=460; MinHeight=330; WindowStartupLocation=WindowStartupLocation.CenterOwner; Ui.Id(this,"ReviewDialog");
        var dock=new DockPanel{Margin=new Thickness(22)}; Content=dock;
        var heading=Ui.Text(title,19); heading.FontWeight=FontWeights.SemiBold; heading.Margin=new Thickness(0,0,0,12); DockPanel.SetDock(heading,Dock.Top);dock.Children.Add(heading);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0)}; DockPanel.SetDock(actions,Dock.Bottom);dock.Children.Add(actions);
        var no=Ui.Button("Отмена","Decline",(_,_)=>DialogResult=false); no.IsCancel=true; actions.Children.Add(no);
        var yes=Ui.Button(allow,"Approve",(_,_)=>DialogResult=true); actions.Children.Add(yes); Loaded+=(_,_)=>no.Focus();
        var body=new TextBox{Text=details,IsReadOnly=true,FontFamily=new FontFamily("Consolas"),FontSize=13,TextWrapping=TextWrapping.NoWrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto}; Ui.Id(body,"ReviewDetails"); dock.Children.Add(body);
    }
}
internal sealed class ProfileSettingsWindow : Window
{
    private readonly CheckBox automatic=new(){Content="Проверять GitHub при запуске",Foreground=Ui.Brush("#DDDFE6"),Margin=new Thickness(0,12,0,0)}; private readonly StudioStore store; private readonly PonyProfile profile; private readonly TextBox endpoint=new(),model=new(); private readonly PasswordBox secret=new(); private readonly TextBlock keyStatus=Ui.Text("",12,"#B3B5BF");
    internal ProfileSettingsWindow(Window owner,StudioStore store,PonyProfile profile)
    {
        this.store=store;this.profile=profile;Owner=owner;Style=(Style)FindResource(typeof(Window));Title="Настройки модели · "+profile.Name;Width=590;Height=585;MinHeight=450;MinWidth=440;WindowStartupLocation=WindowStartupLocation.CenterOwner;Ui.Id(this,"SettingsDialog");
        var dock=new DockPanel{Margin=new Thickness(22)};Content=dock;
        var footer=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0)};DockPanel.SetDock(footer,Dock.Bottom);dock.Children.Add(footer);
        var cancel=Ui.Button("Отмена","CancelSettings",(_,_)=>DialogResult=false);cancel.IsCancel=true;footer.Children.Add(cancel);footer.Children.Add(Ui.Button("Сохранить","SaveProvider",Save));
        var fields=new StackPanel();dock.Children.Add(new ScrollViewer{Content=fields,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        fields.Children.Add(Ui.Text(profile.Name,24));fields.Children.Add(Ui.Text(profile.Role,13,"#B3B5BF"));
        void Field(string label,Control input,string id) {var t=Ui.Text(label,13);t.Margin=new Thickness(0,12,0,4);fields.Children.Add(t);Ui.Id(input,id);fields.Children.Add(input);}
        endpoint.Text=profile.Endpoint;model.Text=profile.Model;Field("Адрес совместимого API",endpoint,"Endpoint");Field("ID модели",model,"Model");Field("Новый API-ключ (необязательно)",secret,"ApiKey");
        keyStatus.Text="Пустое поле не изменяет текущий ключ. Ключ закреплён за адресом API.";keyStatus.Margin=new Thickness(0,5,0,8);fields.Children.Add(keyStatus);
        fields.Children.Add(Ui.Button("Удалить сохранённый ключ для текущего адреса","ForgetKey",(_,_)=>{
            if(MessageBox.Show(this,$"Удалить ключ для {profile.Name} по адресу {profile.Endpoint}?","Удаление ключа",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            try{store.ForgetKey(profile.Id,profile.Endpoint);secret.Clear();keyStatus.Text="Ключ удалён.";}catch{Ui.Issue(this,"Не удалось удалить ключ из системного хранилища.");}}));
        var note=Ui.Text("Локальная модель: адрес loopback. Для облака используйте HTTPS. Запросы передаются выбранному провайдеру напрямую.",12,"#B3B5BF");note.Margin=new Thickness(0,10,0,14);fields.Children.Add(note);
        automatic.IsChecked=store.CheckUpdatesOnStart;Ui.Id(automatic,"CheckUpdatesOnStart");fields.Children.Add(automatic);
        fields.Children.Add(Ui.Button("Импортировать личный портрет…","ImportPortrait",(_,_)=>{
            var open=new OpenFileDialog{Title="Личный портрет",Filter="Изображения|*.png;*.jpg;*.jpeg;*.webp",CheckFileExists=true};
            if(open.ShowDialog(this)!=true)return;
            try{store.ImportAvatar(profile.Id,open.FileName);keyStatus.Text="Личный портрет сохранён на этом ПК.";}catch{Ui.Issue(this,"Изображение не принято. Выберите локальный PNG/JPEG допустимого размера.");}}));
        fields.Children.Add(Ui.Button("Импортировать набор портретов (ZIP)…","ImportPortraitPack",(_,_)=>{
            var open=new OpenFileDialog{Title="Личный набор портретов",Filter="ZIP-архив|*.zip",CheckFileExists=true};
            if(open.ShowDialog(this)!=true)return;
            try{var n=store.ImportAvatarZip(open.FileName);keyStatus.Text=$"Импортировано портретов: {n}.";}catch{Ui.Issue(this,"Набор не принят. Проверьте содержимое ZIP и имена персонажей.");}}));
    }
    void Save(object sender,RoutedEventArgs e)
    {
        var url=endpoint.Text.Trim().TrimEnd('/');var selectedModel=model.Text.Trim();
        if(!Uri.TryCreate(url,UriKind.Absolute,out var uri)||!string.IsNullOrEmpty(uri.UserInfo)||!string.IsNullOrEmpty(uri.Query)||!string.IsNullOrEmpty(uri.Fragment)||!(uri.Scheme=="https"||(uri.Scheme=="http"&&uri.IsLoopback))||selectedModel.Length is 0 or > 200){Ui.Issue(this,"Укажите ID модели и HTTPS-адрес API (для localhost разрешён HTTP).");return;}
        var currentKey=secret.Password; var savedProfile=false;
        try{store.UpdateProfile(profile with{Endpoint=url,Model=selectedModel});savedProfile=true;store.CheckUpdatesOnStart=automatic.IsChecked==true;if(!string.IsNullOrWhiteSpace(currentKey))store.SaveKey(profile.Id,currentKey,url);secret.Clear();DialogResult=true;}
        catch{Ui.Issue(this,savedProfile?"Профиль сохранён, но ключ не записан. Проверьте системное хранилище и попробуйте ещё раз.":"Не удалось сохранить профиль. Проверьте адрес модели и права на папку данных.");}
    }
}
