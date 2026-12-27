using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Speech.Recognition;
using System.Text;

using Canterlot.Studio;

sealed partial class Studio {
    readonly ComposerFiles composerFiles=new();
    string mediaScope="";
    SpeechRecognitionEngine? recognizer;
    readonly System.Windows.Forms.Timer micLimit=new(){Interval=60000};
    readonly StringBuilder transcript=new();
    bool stoppingMic;
    WindowsMicCapture? cloudCapture; CancellationTokenSource? speechUpload;
    bool MicBusy => recognizer!=null || cloudCapture!=null || speechUpload!=null;
    string CurrentScope()=>System.Text.Json.JsonSerializer.Serialize(new[]{root,session,Profile.Id,Profile.Endpoint,Profile.Model,TeamScope()??""});
    void MediaInit(){
        micLimit.Tick+=(_,_)=>{ if(cloudCapture!=null){StopMic();return;} if(recognizer==null)return; if(stoppingMic){CancelMic();MicEvent("error",message:"Распознавание не завершилось. Попробуйте ещё раз.");} else StopMic(); };
        FormClosed+=(_,_)=>{CancelMic(false);micLimit.Dispose();composerFiles.Clear();};
    }
    void SyncMedia(){
        var next=CurrentScope();
        if(mediaScope!=next){CancelMic();mediaScope=next;composerFiles.Bind(next);PostChips();}
    }
    void PostChips()=>Post(new{type="attachments",items=composerFiles.Chips()});
    void MicEvent(string state,string? text=null,string? message=null)=>Post(new{type="dictation",state,text,message});
    bool ReceiveMedia(string action,Func<string,string> get){
        if(action is not ("pickAttachment" or "removeAttachment" or "clearAttachments" or "micStart" or "micStop" or "micCancel"))return false;
        SyncMedia();
        switch(action){
            case "pickAttachment":PickMedia(get("kind"));break;
            case "removeAttachment":composerFiles.Remove(get("id"));PostChips();break;
            case "clearAttachments":composerFiles.Clear();PostChips();break;
            case "micStart":if(get("mode")=="deepseek")StartCloudMic();else StartMic();break;
            case "micStop":StopMic();break;
            case "micCancel":CancelMic();break;
        }
        return true;
    }
    void PickMedia(string kind){
        var filter=kind switch{
            "photo"=>"Фото PNG и JPEG|*.png;*.jpg;*.jpeg",
            "skill"=>"Файл скилла SKILL.md|SKILL.md",
            "code"=>"Исходный код|*.cs;*.fs;*.js;*.jsx;*.ts;*.tsx;*.vue;*.rs;*.go;*.py;*.c;*.cpp;*.h;*.html;*.css;*.xaml;*.java;*.kt;*.swift;*.sql;*.sh;*.ps1;*.gd;*.lua|Другой текстовый файл|*.*",
            "file"=>"Текстовые файлы|*.txt;*.md;*.csv;*.json;*.xml;*.toml;*.yaml;*.yml;*.log|Другой текстовый файл|*.*",
            _=>throw new ArgumentException("Неизвестный вид вложения.")};
        if(kind=="photo"&&!TurnPicture.Supports(Profile.Endpoint,Profile.Model))throw new ArgumentException("Для этой модели передача фото не подтверждена. Поддерживаются DeepSeek Flash, OpenAI GPT-4.1 / mini / nano и GPT-4o mini через официальные API.");
        using var picker=new OpenFileDialog{Filter=filter,RestoreDirectory=true,CheckFileExists=true,Multiselect=false,Title=kind=="skill"?"Прикрепить SKILL.md как контекст":"Выберите вложение к сообщению"};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        if(picker.FileName.StartsWith(@"\\",StringComparison.Ordinal))throw new ArgumentException("Выберите локальный файл, а не сетевой путь.");
        using var f=File.Open(picker.FileName,FileMode.Open,FileAccess.Read,FileShare.Read);
        var name=Path.GetFileName(picker.FileName);var cap=kind=="photo"?10*1024*1024:24000;
        if(f.Length<1||f.Length>cap)throw new ArgumentException(kind=="photo"?"Выберите PNG или JPEG размером до 10 МБ.":"Выберите непустой текстовый файл до 24 КБ.");
        if(kind=="photo")composerFiles.AddPicture(name,NormalizePhoto(f),Profile.Endpoint,Profile.Model);
        else{var bytes=new byte[(int)f.Length];f.ReadExactly(bytes);composerFiles.AddText(kind,name,bytes,store.ReadKey(Profile.Id,Profile.Endpoint));}
        PostChips();
    }
    // Never ship the original file: flatten a bounded raster on white, no EXIF/profile/author.
    static byte[] NormalizePhoto(Stream stream){
        try {
            using var image=Image.FromStream(stream,false,false);
            if((image.RawFormat.Guid!=ImageFormat.Jpeg.Guid&&image.RawFormat.Guid!=ImageFormat.Png.Guid)||(long)image.Width*image.Height>16000000)throw new ArgumentException("Нужен PNG или JPEG размером до 16 мегапикселей.");
            for(int edge=1024;edge>=128;edge/=2){
                double k=Math.Min(1d,edge/(double)Math.Max(image.Width,image.Height));
                using var bitmap=new Bitmap(Math.Max(1,(int)(image.Width*k)),Math.Max(1,(int)(image.Height*k)),PixelFormat.Format24bppRgb);
                using(var g=Graphics.FromImage(bitmap)){g.Clear(Color.White);g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.DrawImage(image,0,0,bitmap.Width,bitmap.Height);}
                using var ms=new MemoryStream();bitmap.Save(ms,ImageFormat.Jpeg);if(ms.Length<=TurnPicture.Limit)return ms.ToArray();
            }
        }catch(Exception ex)when(ex is OutOfMemoryException or System.Runtime.InteropServices.ExternalException){throw new ArgumentException("Не удалось прочитать изображение.");}
        throw new ArgumentException("Не удалось уменьшить изображение.");
    }
    void StartCloudMic(){
        if(MicBusy)return;
        if(!VoiceTranscription.Supports(Profile.Endpoint)||string.IsNullOrWhiteSpace(store.ReadKey(Profile.Id,Profile.Endpoint))){MicEvent("error",message:"Сначала подключите официальный DeepSeek API.");return;}
        try{cloudCapture=new WindowsMicCapture();micLimit.Interval=60000;micLimit.Start();MicEvent("recording",message:"Запись в памяти · до 60 секунд. Отправка только после подтверждения.");}
        catch(InvalidOperationException ex){CancelMic(false);MicEvent("error",message:ex.Message);}
    }
    async Task FinishCloudMic(){
        var capture=cloudCapture;if(capture==null)return;cloudCapture=null;micLimit.Stop();
        using var cts=new CancellationTokenSource();speechUpload=cts;string scoped=CurrentScope();
        try{
            var pcm=capture.Finish();
            try{
                MicEvent("processing");var profile=Profile;var key=store.ReadKey(profile.Id,profile.Endpoint)??"";
                var result=await VoiceTranscription.FromPcmAsync(profile.Endpoint,key,pcm,(title,details)=>MessageBox.Show(this,details,title,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes,cts.Token);
                if(!IsDisposed && scoped==CurrentScope() && !cts.IsCancellationRequested)MicEvent(result==null?"idle":"ready",text:result);
            }finally{Array.Clear(pcm);}
        }catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException){
            if(!IsDisposed && scoped==CurrentScope() && !cts.IsCancellationRequested)MicEvent("error",message:ex is ArgumentException or InvalidOperationException?ex.Message:"Не удалось получить расшифровку. Повторной отправки не было.");
        }finally{capture.Dispose();if(ReferenceEquals(speechUpload,cts))speechUpload=null;}
    }
    void StartMic(){
        if(MicBusy)return;
        // The in-process Windows recognizer never uploads microphone audio.
        try{
            var installed=SpeechRecognitionEngine.InstalledRecognizers();
            var lang=CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            var info=installed.FirstOrDefault(e=>e.Culture.TwoLetterISOLanguageName==lang)??installed.FirstOrDefault();
            if(info==null)throw new InvalidOperationException();
            var engine=new SpeechRecognitionEngine(info);
            recognizer=engine;stoppingMic=false;transcript.Clear();
            engine.LoadGrammar(new DictationGrammar());
            engine.SetInputToDefaultAudioDevice();
            engine.SpeechRecognized+=(_,e)=>{var phrase=e.Result.Text;DispatchMic(engine,()=>{if(transcript.Length+phrase.Length+1<=12000){if(transcript.Length>0)transcript.Append(' ');transcript.Append(phrase);}});};
            engine.RecognizeCompleted+=(_,e)=>DispatchMic(engine,()=>{
                var text=transcript.ToString().Trim();var error=e.Error!=null;
                DisposeMic(engine);
                if(error||text=="")MicEvent("error",message:error?"Windows не смогла распознать речь.":"Речь не распознана. Проверьте микрофон и язык голосового пакета Windows.");
                else MicEvent("ready",text:text);
            });
            engine.RecognizeAsync(RecognizeMode.Multiple);
            micLimit.Interval=60000;micLimit.Start();
            MicEvent("recording",message:"Диктовка локально · "+info.Culture.DisplayName+" · до 60 секунд");
        }catch(Exception ex)when(ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException or PlatformNotSupportedException or UnauthorizedAccessException){
            CancelMic(false);MicEvent("error",message:"Локальная диктовка недоступна. Проверьте разрешение на микрофон и установленный распознаватель речи Windows. Аудио не отправлено.");
        }
    }
    void DispatchMic(SpeechRecognitionEngine engine,Action action){
        if(IsDisposed||Disposing||!IsHandleCreated)return;
        try{BeginInvoke((Action)(()=>{if(!IsDisposed&&ReferenceEquals(recognizer,engine))action();}));}catch(InvalidOperationException){}
    }
    void StopMic(){
        if(cloudCapture!=null){_=FinishCloudMic();return;}
        if(recognizer==null||stoppingMic)return;
        try{stoppingMic=true;micLimit.Stop();micLimit.Interval=7000;micLimit.Start();MicEvent("processing");recognizer.RecognizeAsyncStop();}
        catch(InvalidOperationException){CancelMic();MicEvent("error",message:"Не удалось завершить диктовку.");}
    }
    void DisposeMic(SpeechRecognitionEngine engine){
        micLimit.Stop();recognizer=null;stoppingMic=false;transcript.Clear();engine.Dispose();
    }
    void CancelMic(bool notify=true){
        if(cloudCapture!=null||speechUpload!=null){cloudCapture?.Dispose();cloudCapture=null;speechUpload?.Cancel();speechUpload=null;micLimit.Stop();if(notify)MicEvent("idle");return;}
        if(recognizer==null)return;var engine=recognizer;recognizer=null;
        try{engine.RecognizeAsyncCancel();}catch(InvalidOperationException){}finally{DisposeMic(engine);}
        if(notify)MicEvent("idle");
    }
}
