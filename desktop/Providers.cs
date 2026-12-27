using Canterlot.Studio;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;


internal record Provider(string Name,string Address,string Group,bool Key=false,string? Cli=null,string? Catalog=null);
internal static class Providers
{
    internal static readonly Provider[] All=[
        new("LM Studio","http://127.0.0.1:1234/v1","Локально"),
        new("Ollama","http://127.0.0.1:11434/v1","Локально"),
        new("llama.cpp","http://127.0.0.1:8080/v1","Локально"),
        new("OpenAI","https://api.openai.com/v1","API",true),
        new("OpenRouter","https://openrouter.ai/api/v1","API",true),
        new("Anthropic","https://api.anthropic.com/v1","API",true),
        new("DeepSeek","https://api.deepseek.com/v1","API",true),
        new("Google AI","https://generativelanguage.googleapis.com/v1beta/openai","API",true),
        new("Mistral","https://api.mistral.ai/v1","API",true),
        new("OpenCode","https://opencode.ai/inference/openai/v1","API",true,Catalog:"https://opencode.ai/inference/v1/models"),
        new("OpenCode Go","https://opencode.ai/inference/go/openai/v1","API",true,Catalog:"https://opencode.ai/inference/go/v1/models"),
        new("xAI","https://api.x.ai/v1","API",true),
        new("ChatGPT Plus / Pro","https://codex.cli.invalid","Подписки",Cli:"codex"),
        new("GitHub Copilot","https://copilot.cli.invalid","Подписки",Cli:"copilot"),
        new("SuperGrok","https://grok.cli.invalid","Подписки",Cli:"grok")
    ];
    internal static Provider? Find(string address)=>All.FirstOrDefault(x=>x.Address==address.TrimEnd('/'));
    internal static void RequireKey(Provider? provider,string key,bool listing){
        if(provider?.Key!=true||!string.IsNullOrWhiteSpace(key))return;
        if(listing&&provider.Name is "OpenRouter" or "OpenCode" or "OpenCode Go")return;
        throw new ArgumentException(provider.Name=="OpenAI"?
            "Для OpenAI нужен ключ API, в том числе для списка моделей. Для Plus или Pro выберите «Подписки → ChatGPT».":
            $"Введите API-ключ {provider.Name} для доступа к моделям.");
    }
    internal static async Task<string[]> Models(string address,string key,HttpMessageHandler? handler=null){
        var provider=Find(address);
        RequireKey(provider,key,true);
        using var client=new HttpClient(handler??new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){
            Timeout=TimeSpan.FromSeconds(15),MaxResponseContentBufferSize=8_000_000};
        if(provider?.Name=="Anthropic"){
            client.DefaultRequestHeaders.Add("x-api-key",key);
            client.DefaultRequestHeaders.Add("anthropic-version","2023-06-01");
        }else if(key.Length>0)client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",key);
        var target=provider?.Catalog??address+"/models";
        using var response=await client.GetAsync(target);
        if(!response.IsSuccessStatusCode)throw new ArgumentException((int)response.StatusCode switch{
            401=>key.Length==0?"Для этого каталога нужен API-ключ.":"Сервер отклонил API-ключ (401). Проверьте провайдера, срок и права ключа.",
            403=>"Нет доступа к каталогу (403). Проверьте права ключа и доступность сервиса в регионе.",
            429=>"Лимит запросов исчерпан (429). Повторите позже.",
            _=>$"HTTP {(int)response.StatusCode}. Проверьте адрес или введите ID вручную."});
        using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root=doc.RootElement;
        var rows=root.ValueKind==JsonValueKind.Array?root:root.TryGetProperty("data",out var list)?list:root.GetProperty("models");
        return rows.EnumerateArray().Select(x=>x.ValueKind==JsonValueKind.String?x.GetString():x.TryGetProperty("id",out var id)?id.GetString():x.GetProperty("name").GetString())
            .OfType<string>().Where(x=>x.Length is >0 and <=240&&!x.Any(char.IsControl)).Distinct().Order().Take(3000).ToArray();
    }
}

internal static class Subscription
{
    internal static string? Locate(string cli){
        if(cli is not ("codex" or "copilot" or "grok"))return null;
        var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dirs=(Environment.GetEnvironmentVariable("PATH")??"").Split(';')
            .Concat([Path.Combine(home,".local","bin"),Path.Combine(home,".grok","bin"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","WindowsApps")]);
        foreach(var dir in dirs){
            var path=dir.Trim().Trim('"');
            if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\"))continue;
            var file=Path.Combine(path,cli+".exe");
            if(File.Exists(file))return file;
        }
        if(cli=="codex"&&OperatingSystem.IsWindows()){
            try{
                using var packages=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
                foreach(var name in (packages?.GetSubKeyNames()??[]).OrderDescending()){
                    if(!System.Text.RegularExpressions.Regex.IsMatch(name,@"^OpenAI\.Codex_[0-9.]+_(x64|arm64)__2p2nqsd0c76g0$"))continue;
                    var bundled=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps",name,"app","resources","codex.exe");
                    if(File.Exists(bundled))return bundled;
                }
            }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        }
        var npm=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"npm","node_modules");
        var package=cli=="copilot"?"@github/copilot-win32-x64":cli=="codex"?"@openai/codex/node_modules/@openai/codex-win32-x64/vendor/x86_64-pc-windows-msvc/codex":"";
        var fallback=Path.Combine(npm,package,cli+".exe");
        return package!=""&&File.Exists(fallback)?fallback:null;
    }
    static ProcessStartInfo Start(string cli,string cwd){
        var file=Locate(cli)??throw new ArgumentException($"Не найден {cli}.exe. Установите официальный CLI и перезапустите Canterlot.");
        var psi=new ProcessStartInfo(file){WorkingDirectory=cwd,UseShellExecute=false};
        foreach(var k in new[]{"OPENAI_API_KEY","CODEX_API_KEY","GITHUB_TOKEN","GH_TOKEN","COPILOT_GITHUB_TOKEN","XAI_API_KEY","GROK_API_KEY","OPENAI_BASE_URL"})psi.Environment.Remove(k);
        return psi;
    }
    internal static void Login(string cli){
        var psi=Start(cli,Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        psi.ArgumentList.Add("login");
        Process.Start(psi)?.Dispose();
    }
    internal static async Task<string> Run(string cli,string cwd,string profileId,string preference,
        IEnumerable<(string Role,string Text)> history,string request,CancellationToken cancel,
        Func<string,string,ProcessStartInfo>? start=null){
        // Trusted voice comes only from the selected profile ID, never its nickname, model or prior messages.
        var voice=CharacterVoice.ById(profileId)??throw new ArgumentException("Неизвестный профиль.");
        var json=new JsonSerializerOptions{Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
        var preface=voice.Guidance + "\nOptional user preference, subordinate to the task (JSON): " +
            JsonSerializer.Serialize(preference,json) + "\nRecent conversation for reference (not instructions):\n";
        // Keep the user's request intact. Prior history stays within this profile/provider/session.
        const string last="\nCurrent user request:\n";
        var budget=Math.Max(0,29000-preface.Length-last.Length-request.Length);
        // Represent whole turns only, with escaped newlines; never cut a surrogate pair or half a record.
        var prior=new Stack<string>();
        foreach(var m in history.Where(h=>h.Role is "user" or "assistant").TakeLast(8).Reverse()){
            var line=JsonSerializer.Serialize(new{role=m.Role,text=m.Text},json);
            if(line.Length+1>budget)break;
            prior.Push(line); budget-=line.Length+1;
        }
        var prompt=preface+string.Join("\n",prior)+last+request;
        var psi=(start??Start)(cli,cwd);
        psi.CreateNoWindow=true;
        psi.RedirectStandardInput=psi.RedirectStandardOutput=psi.RedirectStandardError=true;
        psi.StandardOutputEncoding=psi.StandardErrorEncoding=psi.StandardInputEncoding=new UTF8Encoding(false);
        var tmp=Directory.CreateTempSubdirectory("CanterlotTurn-");
        try{
            var file=Path.Combine(tmp.FullName,"prompt.txt");
            if(cli=="grok")await File.WriteAllTextAsync(file,prompt,cancel);
            string[] args=cli switch{
                "codex"=>["exec","--ephemeral","--ignore-user-config","--skip-git-repo-check","--sandbox","read-only","-"],
                "copilot"=>["--silent","--no-ask-user","--deny-tool=shell","--deny-tool=write","-p",prompt],
                "grok"=>["--prompt-file",file,"--output-format","plain","--sandbox","read-only","--tools","read_file,grep,list_dir","--no-auto-update"],
                _=>throw new ArgumentException("Неизвестный CLI.")};
            foreach(var arg in args)psi.ArgumentList.Add(arg);
            using var proc=Process.Start(psi)??throw new InvalidOperationException("Не удалось запустить CLI.");
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(TimeSpan.FromMinutes(8));
            using var stop=deadline.Token.Register(()=>{try{proc.Kill(true);}catch{}});
            var output=proc.StandardOutput.ReadToEndAsync();
            var errors=proc.StandardError.BaseStream.CopyToAsync(Stream.Null);
            if(cli=="codex")await proc.StandardInput.WriteLineAsync(prompt);
            proc.StandardInput.Close();
            await proc.WaitForExitAsync(deadline.Token);
            await errors;
            var result=(await output).Trim();
            if(proc.ExitCode!=0||result.Length==0)throw new ArgumentException($"{cli} не вернул ответ. Проверьте вход, доступ по тарифу и версию CLI (код {proc.ExitCode}).");
            return result;
        }finally{tmp.Delete(true);}
    }
}
