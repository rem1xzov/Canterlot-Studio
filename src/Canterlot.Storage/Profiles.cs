using System.Text.Json;
namespace Canterlot.Storage;

public sealed record PonyProfile(string Id,string Name,string Role,string Color,string Prompt,string Endpoint,string Model);
public sealed record ChatMessage(string Role,string Text);
public sealed record ChatSession(string Id,string Title);

internal static class Catalog
{
    internal const string Local = "http://127.0.0.1:1234/v1";
    internal static readonly PonyProfile[] Defaults = [
        New("rainbow-dash","Радуга Дэш","Кодинг","56bafa","Реализуй задачу небольшими проверяемыми шагами."),
        New("twilight-sparkle","Твайлайт Спаркл","Архитектура","b791fc","Изучи зависимости и границы модулей."),
        New("rarity","Рарити","Интерфейс","d9bcef","Уделяй внимание типографике и доступности."),
        New("fluttershy","Флаттершай","QA","f1d77c","Ищи граничные случаи и проверяй их тестами."),
        New("pinkie-pie","Пинки Пай","Идеи","ff89bc","Предлагай неожиданные практичные решения."),
        New("applejack","Эплджек","Рефакторинг","ffac69","Упрощай код без изменения поведения."),
        New("sunset-shimmer","Сансет Шиммер","Отладка","ff8466","Воспроизведи сбой, затем проверь исправление."),
        New("starlight-glimmer","Старлайт Глиммер","Интеграции","72ded1","Проверяй контракты API и обработку ошибок."),
        New("princess-celestia","Принцесса Селестия","Координация","ffe0ac","Распредели задачи по ролям и сведи результаты."),
        New("princess-luna","Принцесса Луна","Безопасность","92a4ff","Оцени риски и предложи меры защиты."),
        New("princess-cadance","Принцесса Кейденс","Документация","f69ecf","Объясняй через воспроизводимые примеры.")
    ];
    static PonyProfile New(string id,string name,string role,string tint,string prompt) =>
        new(id,name,role,"#"+tint,prompt,Local,"local-model");
    internal static int Index(string id)
    {
        int i=Array.FindIndex(Defaults,p=>p.Id==id);
        return i>=0?i:throw new ArgumentException("Unknown profile ID.");
    }
    internal static string Endpoint(string? input)
    {
        if(string.IsNullOrWhiteSpace(input) || input.Length>2048 || input.Any(c=>char.IsWhiteSpace(c)||char.IsControl(c)||c is '\\' or '#' or '?')
            || !Uri.TryCreate(input,UriKind.Absolute,out var uri) || uri.UserInfo.Length!=0 || uri.Host.Length==0
            || !(uri.Scheme=="https" || uri.Scheme=="http" && uri.Host.ToLowerInvariant() is "localhost" or "127.0.0.1" or "[::1]"))
            throw new ArgumentException("Use HTTPS or a local loopback endpoint without credentials, query or fragment.");
        return uri.AbsoluteUri.TrimEnd('/');
    }
    internal static PonyProfile Validate(PonyProfile p)
    {
        Index(p.Id);
        if(string.IsNullOrWhiteSpace(p.Name)||p.Name.Length>64||string.IsNullOrWhiteSpace(p.Role)||p.Role.Length>128
           ||p.Prompt is null||p.Prompt.Length>4000||string.IsNullOrWhiteSpace(p.Model)||p.Model.Length>256
           ||p.Color is null||p.Color.Length!=7||p.Color[0]!='#'||!p.Color.Skip(1).All(Uri.IsHexDigit)
           ||p.Name.Any(char.IsControl)||p.Role.Any(char.IsControl)||p.Model.Any(char.IsControl))
            throw new ArgumentException("Invalid profile.");
        return p with {Endpoint=Endpoint(p.Endpoint)};
    }
}

// One-time allowlist migration; unknown or obsolete fields (including old transcripts)
// are never copied. Reading a legacy data folder cannot enroll or contact a provider.
internal static class LegacySettings
{
    internal static PonyProfile[] Read(string legacyFolder)
    {
        var path=Path.Combine(legacyFolder,"settings.json");
        if(!File.Exists(path))return Catalog.Defaults.ToArray();
        using var settings=JsonDocument.Parse(Disk.Read(path,256*1024));
        var root=settings.RootElement;
        string baseUrl=Get(root,"base")??Catalog.Local, baseModel=Get(root,"model")??"local-model";
        var team=root.GetProperty("team");
        if(team.ValueKind!=JsonValueKind.Array||team.GetArrayLength()!=11)throw new InvalidDataException("Invalid legacy roster.");
        return Catalog.Defaults.Select((p,i)=>{
            var key=i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var row=team[i]; if(row.ValueKind!=JsonValueKind.Array||row.GetArrayLength()!=4)throw new InvalidDataException("Invalid legacy profile.");
            string? route=root.TryGetProperty("routes",out var routes)?Get(routes,key):null;
            var url=Catalog.Endpoint(string.IsNullOrEmpty(route)?baseUrl:route);
            var model=root.TryGetProperty("models",out var models)&&models.TryGetProperty(url,out var byId)?Get(byId,key):null;
            return Catalog.Validate(p with {Name=row[0].GetString()!,Role=row[1].GetString()!,Color="#"+row[2].GetString(),Prompt=row[3].GetString()!, Endpoint=url,Model=string.IsNullOrWhiteSpace(model)?baseModel:model});
        }).ToArray();
    }
    static string? Get(JsonElement obj,string key) =>
        obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(key,out var f)&&f.ValueKind==JsonValueKind.String?f.GetString():null;
}
