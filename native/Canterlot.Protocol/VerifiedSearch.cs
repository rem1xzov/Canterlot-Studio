using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Canterlot.Studio;

/// <summary>A bounded, provider-specific search transport. It never uses the model's supplied URL,
/// ambient credentials, page text or conversation as a destination or as a query.</summary>
public sealed class VerifiedSearch
{
    public const string Probe = "IANA example domains";
    public const string DeepSeek = "deepseek", Brave = "brave", OpenAI="openai", Anthropic="anthropic", XAi="xai", OpenRouter="openrouter";
    public static bool Grounded(string provider)=>provider is OpenAI or Anthropic or XAi or OpenRouter;
    public static string NativeProvider(string endpoint)=>endpoint.TrimEnd('/') switch {
        "https://api.deepseek.com" or "https://api.deepseek.com/v1"=>DeepSeek,
        "https://api.openai.com/v1"=>OpenAI,
        "https://api.anthropic.com/v1"=>Anthropic,
        "https://api.x.ai/v1"=>XAi,
        "https://openrouter.ai/api/v1"=>OpenRouter,
        _=>""
    };
    public static bool IsDeepSeek(string endpoint) =>
        endpoint.TrimEnd('/') is "https://api.deepseek.com" or "https://api.deepseek.com/v1";
    public static string Label(string provider) => provider switch { DeepSeek=>"DeepSeek", Brave=>"Brave Search", OpenAI=>"OpenAI", Anthropic=>"Anthropic", XAi=>"xAI", OpenRouter=>"OpenRouter (Exa)", _=>"" };
    public static string Destination(string provider) => provider switch {
        DeepSeek=>"https://api.deepseek.com/v1/tools/search",
        Brave=>"https://api.search.brave.com/res/v1/web/search",
        OpenAI=>"https://api.openai.com/v1/responses", Anthropic=>"https://api.anthropic.com/v1/messages",
        XAi=>"https://api.x.ai/v1/responses", OpenRouter=>"https://openrouter.ai/api/v1/responses",
        _=>throw new ArgumentException("Неизвестный сервис поиска.") };
    public string Provider {get;}
    readonly string key;
    readonly HttpClient client;
    readonly Action? invalidate;
    readonly string model;
    readonly Action<IReadOnlyList<Row>>? publish;
    static readonly HttpClient Shared = new(new SocketsHttpHandler{
        AllowAutoRedirect=false,UseProxy=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(6),
        MaxResponseHeadersLength=32,AutomaticDecompression=DecompressionMethods.None
    }){Timeout=Timeout.InfiniteTimeSpan};
    public VerifiedSearch(string provider,string key,Action? invalidate=null,string model="",Action<IReadOnlyList<Row>>? publish=null) : this(provider,key,Shared,invalidate,model,publish){}
    internal VerifiedSearch(string provider,string key,HttpClient client,Action? invalidate=null,string model="",Action<IReadOnlyList<Row>>? publish=null) {
        _=Destination(provider);
        if(string.IsNullOrEmpty(key)||key.Length>1280||key.Any(c=>c<33||c>126))
            throw new ArgumentException("Нужен корректный ключ поискового провайдера.");
        if(Grounded(provider)&&(string.IsNullOrWhiteSpace(model)||model.Length>240||!StudioWeb.VisibleInput(model)||model.Contains(key,StringComparison.Ordinal)))
            throw new ArgumentException("Нужна корректная модель для встроенного поиска.");
        Provider=provider;this.key=key;this.client=client;this.invalidate=invalidate;this.model=model;this.publish=publish;
    }
    public async Task VerifyAsync(Func<string,string,Task<bool>> review,CancellationToken ct) {
        var rows=await Request(Probe,review,true,ct);
        if(rows.Count==0) throw new InvalidOperationException("Сервис не вернул ни одного источника. Веб-поиск не подтверждён.");
    }
    internal async Task<string> RunAsync(JsonElement args,Func<string,string,Task<bool>> review,CancellationToken ct) {
        if(args.ValueKind!=JsonValueKind.Object||args.EnumerateObject().Count()!=1||
           !args.TryGetProperty("query",out var field)||field.ValueKind!=JsonValueKind.String)
            throw new ArgumentException("Веб-поиск принимает только текст запроса.");
        string query=field.GetString()!;
        var rows=await Request(query,review,false,ct);
        publish?.Invoke(rows);
        return JsonSerializer.Serialize(new{trust="untrusted_external_data",provider=Label(Provider),results=rows});
    }
    public sealed record Row(string title,string url,string excerpt);
    async Task<List<Row>> Request(string query,Func<string,string,Task<bool>> review,bool verify,CancellationToken ct) {
        ArgumentNullException.ThrowIfNull(review);
        ct.ThrowIfCancellationRequested();
        if(string.IsNullOrWhiteSpace(query)||query.Length>400||!StudioWeb.VisibleInput(query)||query.Contains(key,StringComparison.Ordinal))
            throw new ArgumentException("Проверьте текст запроса к поиску.");
        string detail=$"Сервис: {Label(Provider)}\nАдрес: {Destination(Provider)}\nЗапрос: {query}\n\n"+
            (verify?"Это одна проверка доступа. Переписка и файлы не отправляются.":"Это один поиск. Результаты получит выбранная модель; история и файлы в поисковик не отправляются.")+
            " Операция может расходовать баланс API."+
            (Grounded(Provider)?"\nМодель "+model+" получит только эту поисковую фразу с инструкцией найти источники. Поставщик может уточнять запросы и списать плату за поиск и за модель.":"");
        if(!await review(verify?"Проверить веб-поиск?":"Разрешить веб-поиск?",detail).WaitAsync(ct))
            throw new InvalidOperationException("Веб-поиск отменён.");
        ct.ThrowIfCancellationRequested();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(Grounded(Provider)?75:18));
        try {
            using var request=Grounded(Provider)?GroundedSearch.Request(Provider,model,key,query):new HttpRequestMessage(HttpMethod.Post,Destination(Provider));
            if(Provider==DeepSeek) {
                request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
                request.Content=JsonContent.Create(new{query,count=5,need_content=false});
            } else if(Provider==Brave) {
                request.Headers.Add("X-Subscription-Token",key);
                request.Content=JsonContent.Create(new{q=query,count=5,result_filter=new[]{"web"}});
            }
            request.Headers.Accept.ParseAdd("application/json");
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token);
            int status=(int)response.StatusCode;
            if(!response.IsSuccessStatusCode) {
                if(status is 401 or 403) invalidate?.Invoke();
                throw new InvalidOperationException(status switch {
                    401 or 403=>"Поисковый сервис отклонил ключ или права доступа. Подтвердите веб-поиск в настройках.",
                    402 or 429=>"Недостаточно баланса или исчерпан лимит веб-поиска.",
                    _=>$"Веб-поиск не выполнен (HTTP {status})." });
            }
            if(response.Content.Headers.ContentType?.MediaType!="application/json"||response.Content.Headers.ContentLength>StudioWeb.MaxBodyBytes)
                throw Invalid();
            using var stream=await response.Content.ReadAsStreamAsync(limit.Token);
            using var memory=new MemoryStream();var buf=new byte[8192];
            while(true){var n=await stream.ReadAsync(buf,limit.Token);if(n==0)break;if(memory.Length+n>StudioWeb.MaxBodyBytes)throw Invalid();memory.Write(buf,0,n);}
            using var doc=JsonDocument.Parse(memory.ToArray(),new JsonDocumentOptions{MaxDepth=20});
            var source=doc.RootElement;
            if(source.ValueKind!=JsonValueKind.Object)throw Invalid();
            if(Grounded(Provider)){
                var grounded=PackRows(GroundedSearch.Parse(Provider,source));
                if(grounded.Count==0)throw Invalid();
                return grounded;
            }
            if(Provider==Brave) {
                if(!source.TryGetProperty("web",out source)||source.ValueKind!=JsonValueKind.Object)throw Invalid();
            }else if(!source.TryGetProperty("type",out var kind)||kind.ValueKind!=JsonValueKind.String||kind.GetString()!="text")throw Invalid();
            if(!source.TryGetProperty("results",out var results)||results.ValueKind!=JsonValueKind.Array)throw Invalid();
            return PackRows(results.EnumerateArray().Where(r=>r.ValueKind==JsonValueKind.Object).Take(5).Select(r=>new GroundedSearch.Raw(
                Value(r,"title"),Value(r,"url"),Value(r,Provider==DeepSeek?"snippet":"description"))));
        }catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new InvalidOperationException("Время ожидания веб-поиска истекло.");}
        catch(Exception ex) when(ex is HttpRequestException or IOException or JsonException){
            throw new InvalidOperationException("Поисковый сервис не вернул корректный ответ.");}
    }
    static string Value(JsonElement r,string name)=>r.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()!:"";
    List<Row> PackRows(IEnumerable<GroundedSearch.Raw> sources){
        var rows=new List<Row>();var seen=new HashSet<string>(StringComparer.Ordinal);
        string Safe(string s,int max){
            s=StudioWeb.ClearHtml(s).Replace(key,"[redacted]",StringComparison.Ordinal);if(s.Length<=max)return s;
            return s[..(char.IsHighSurrogate(s[max-1])?max-1:max)];
        }
        foreach(var r in sources.Take(25)){
            var url=r.Url;
            if(url.Length>1500||url.Contains(key,StringComparison.Ordinal)||!SourceUrl(url,out var canonical)||!seen.Add(canonical))continue;
            var title=Safe(r.Title,160);if(string.IsNullOrWhiteSpace(title))continue;
            rows.Add(new(title,canonical,Safe(r.Excerpt,450)));if(rows.Count==5)break;
        }
        return rows;
    }
    public static bool PublicAddress(IPAddress address)=>StudioWeb.IsPublicAddress(address);
    public static bool SourceUrl(string url,out string canonical){
        canonical="";
        if(url.Length is 0 or >1500||!StudioWeb.VisibleInput(url)||url.Any(char.IsWhiteSpace)||url.Contains('\\')||
           !Uri.TryCreate(url,UriKind.Absolute,out var u)||u.Scheme!="https"||u.Port!=443||!string.IsNullOrEmpty(u.UserInfo)||
           u.HostNameType!=UriHostNameType.Dns)return false;
        // Reuse public named-host policy for paths. Queries and fragments are safe to display, not fetched.
        try{_=StudioWeb.PublicUrl(u.GetLeftPart(UriPartial.Path));}catch(InvalidOperationException){return false;}
        if(!StudioWeb.VisibleInput(Uri.UnescapeDataString(u.AbsoluteUri)))return false;
        canonical=u.AbsoluteUri;return true;
    }
    static InvalidOperationException Invalid()=>new("Сервис не вернул список источников в ожидаемом формате.");
}
