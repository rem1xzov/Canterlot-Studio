using System.Text.Json;
using Canterlot.Storage;
using Canterlot.Studio;

sealed partial class Studio
{
    // Team membership is an explicit choice in this window. A model suggestion or an
    // old chat must never switch the recipient, start another agent or spawn a child.
    string[] teamIds=[];
    string? TeamLead => teamIds.Contains("princess-celestia",StringComparer.Ordinal)
        ?"princess-celestia":teamIds.FirstOrDefault();
    string? TeamScope()=>teamIds.Length==0?null:"team:v2:"+JsonSerializer.Serialize(teamIds);
    void ResetTeam()=>teamIds=[];
    static string[] ReadTeamIds(JsonElement m,bool allowEmpty)
    {
        if(!m.TryGetProperty("teamIds",out var a)||a.ValueKind!=JsonValueKind.Array||
            a.GetArrayLength()>11||!allowEmpty&&a.GetArrayLength()==0)throw new ArgumentException("Выберите от одного до 11 участников.");
        var ids=a.EnumerateArray().Select(i=>i.ValueKind==JsonValueKind.String?i.GetString()??"":"").ToArray();
        if(ids.Length>0&&!ids.Contains("princess-celestia",StringComparer.Ordinal))throw new ArgumentException("Ведущая команды — Принцесса Селестия. Откройте выбор субагентов заново.");
        return ids.Length==0?ids:TeamContext.Validate(ids).ToArray();
    }
    void SetTeam(string[] ids)
    {
        if(ids.SequenceEqual(teamIds,StringComparer.Ordinal))return;
        if(MicBusy||composerFiles.HasItems)throw new ArgumentException("Сначала завершите диктовку и уберите вложения из черновика.");
        if(ids.Length!=0){
            if(store.IsChatWorkspace(root))throw new ArgumentException("Для команды сначала откройте общую папку проекта.");
            if(Providers.Find(Profile.Endpoint)?.Cli!=null)throw new ArgumentException("Для команды выберите API или локальную модель. Подписками управляет внешний CLI.");
        }
        teamIds=ids;session=store.SelectedSession(root,Profile,TeamScope());
        ClearSearchSources();
    }
    static string ShortDetail(string text)
    {
        if(text.Length<=600)return text;
        int n=599;if(char.IsHighSurrogate(text[n-1]))n--;
        return text[..n]+"…";
    }
    static string UiPhase(string phase)=>phase switch {"solo"=>"work","synthesize"=>"synthesis",_=>phase};
    static string UiStatus(string status)=>status switch {"completed"=>"done",_=>status};

    async Task SendTeamTurn(string text,bool web,bool recall)
    {
        var ids=teamIds.ToArray();var scope=TeamScope();var lead=TeamLead;
        if(ids.Length==0||scope==null||lead==null||store.IsChatWorkspace(root))throw new ArgumentException("Сначала откройте проект и выберите команду.");
        if(MicBusy||composerFiles.HasItems||web||recall)throw new ArgumentException("Для командного хода завершите диктовку, уберите вложения и выключите веб-поиск и поиск по старым чатам.");
        if(string.IsNullOrWhiteSpace(text)||text.Length>24000)throw new ArgumentException("Введите до 24 000 символов.");
        var route=Profile;var provider=Providers.Find(route.Endpoint);
        if(provider?.Cli!=null)throw new ArgumentException("Команда работает через локальную модель или API, а не через CLI подписки.");
        // Capture *one* route and key. Never look up or mix teammates' personal profiles.
        var workspace=root;var sid=session;var key=store.ReadKey(route.Id,route.Endpoint);
        Providers.RequireKey(provider,key??"",false);
        var history=store.RecentHistory(workspace,route,sid,scope).Select(h=>(h.Role,h.Text)).ToArray();
        var runId=Guid.NewGuid().ToString("N");var turns=TeamOrchestrator.StageLimit(ids);
        var fallback=ids.Length>1 && ids.Any(TeamOrchestrator.CanRecoverWriter);
        string Name(string id)=>CharacterVoice.ById(id)!.Russian;
        var roster=string.Join(", ",ids.Select(Name));
        using var cts=new CancellationTokenSource(TeamOrchestrator.Deadline);active=cts;
        var resultSnippets=new Dictionary<(string member,string phase),string>();
        void Progress(TeamStep s){
            if(IsDisposed||Disposing||active!=cts)return;
            if(InvokeRequired){Invoke((Action)(()=>Progress(s)));return;}
            var phase=UiPhase(s.Phase);var status=UiStatus(s.Status);
            var detail=status=="done"&&resultSnippets.TryGetValue((s.MemberId,phase),out var snippet)?snippet:ShortDetail(s.Detail);
            Post(new{type="teamProgress",runId,personId=s.MemberId,phase,status,detail});
        }
        try{
            if(!await ReviewTurn("Запустить выбранную команду?",
                $"Координатор: {Name(lead)}\nУчастники ({ids.Length}): {roster}\nПроект: {workspace}\nМодель для всех: {route.Model}\nАдрес: {route.Endpoint}\n\n"+
                (fallback?"При сбое технического исполнителя другой выбранный разработчик или сама Селестия может один раз принять правки; Флаттершай может повторить проверку. ":"")+
                $"До {turns} этапов работы. На этапе может быть несколько запросов к модели; каждый оплачивается по вашему тарифу. "+
                "Участники видят задачу, итоги предыдущих этапов и недавнюю историю только этого состава. Они могут читать выбранный проект. Каждая предлагаемая правка или команда потребует отдельного подтверждения. Остановка не отменяет уже принятые действия.",cts.Token))
                throw new ArgumentException("Запуск команды отменён. Запрос модели не отправлялся.");
            Task<string> InvokeMember(TeamCall call,CancellationToken cancel){
                cancel.ThrowIfCancellationRequested();
                // The scheduler need not have a WebView2 STA. Begin the actual host, Review,
                // and all per-role UI updates on the form, without blocking on its async work.
                return InvokeRequired?(Task<string>)Invoke((Func<Task<string>>)(()=>InvokeOnForm(call,cancel)))!:InvokeOnForm(call,cancel);
            }
            async Task<string> InvokeOnForm(TeamCall call,CancellationToken cancel){
                cancel.ThrowIfCancellationRequested();
                string member=call.MemberId,phase=UiPhase(call.Phase);
                Task<bool> Review(string title,string details)=>ReviewTurn(Name(member)+" · "+title,details,cancel);
                void OnEvent(string kind,string value){
                    if(cancel.IsCancellationRequested||active!=cts||kind=="delta")return;
                    // Raw partial prose/reasoning is not a status. Only forward public
                    // action labels until the host supplies a canonical, redacted answer.
                    Post(new{type="teamProgress",runId,personId=member,phase,status="running",detail=ShortDetail(value)});
                }
                var answer=await host.RunAsync(workspace,route.Endpoint,route.Model,key,member,call.Prompt,
                    history,Review,OnEvent,cancel,stage:call.Stage,team:call.Context);
                cancel.ThrowIfCancellationRequested();
                resultSnippets[(member,phase)]=ShortDetail(answer);
                return answer;
            }
            var result=await TeamOrchestrator.RunAsync(ids,text,InvokeMember,Progress,cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            Post(new{type="teamFinished",runId,complete=result.Complete});
            string response=result.Complete?result.Text:"Команда выполнила задачу не полностью. Уже подтверждённые операции не отменены.\n\n"+result.Text;
            var first=store.History(workspace,route,sid,scope).Count==0;
            store.AppendTurn(workspace,route,sid,text,response,scope);
            if(first){
                var title=string.Join(" ",text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
                store.SaveSession(workspace,route,new ChatSession(sid,title[..Math.Min(72,title.Length)]),scope);
            }
        }finally{active=null;}
    }
}
