using System.Text.Json;
using System.Text.Encodings.Web;

namespace Canterlot.Studio;

// A planner can suggest *checks*, not tools, recipients, permissions or new requirements.
// Match every entry back to an exact excerpt of this user request. A malformed plan simply
// leaves the original request in place; names or examples from a benchmark are not special.
internal enum AcceptanceKind { Unknown, Review, Edit }
internal sealed record TeamAcceptance(AcceptanceKind Kind, IReadOnlyList<(string Quote,string Check)> Checks)
{
    internal bool ExpectsEdit => Kind==AcceptanceKind.Edit;
    internal static TeamAcceptance Read(string task,string report)
    {
        if(report.Length>6000)return new(AcceptanceKind.Unknown,[]);
        try{
            var input=report.Trim();
            if(input.StartsWith("```",StringComparison.Ordinal) && input.EndsWith("```",StringComparison.Ordinal)){
                int line=input.IndexOf('\n');if(line<0 || line>=input.Length-3)return new(AcceptanceKind.Unknown,[]);
                input=input[(line+1)..^3].Trim();
            }
            using var doc=JsonDocument.Parse(input,new JsonDocumentOptions{MaxDepth=5});
            var r=doc.RootElement;
            if(r.ValueKind!=JsonValueKind.Object || !r.TryGetProperty("kind",out var kind) || kind.ValueKind!=JsonValueKind.String ||
               kind.GetString() is not ("edit" or "review") || !r.TryGetProperty("requirements",out var arr) || arr.ValueKind!=JsonValueKind.Array)
                return new(AcceptanceKind.Unknown,[]);
            var checks=new List<(string,string)>();
            foreach(var item in arr.EnumerateArray().Take(8)){
                if(item.ValueKind!=JsonValueKind.Object || !item.TryGetProperty("quote",out var q) || q.ValueKind!=JsonValueKind.String ||
                   !item.TryGetProperty("check",out var c) || c.ValueKind!=JsonValueKind.String)continue;
                var quote=(q.GetString()??"").Trim();var check=(c.GetString()??"").Trim();
                if(quote.Length is <1 or >180 || check.Length is <1 or >150 || !task.Contains(quote,StringComparison.Ordinal) || checks.Any(x=>x.Item1==quote))continue;
                checks.Add((quote,check));
            }
            return new(checks.Count==0 ? AcceptanceKind.Unknown : kind.GetString()=="edit" ? AcceptanceKind.Edit : AcceptanceKind.Review,checks);
        }catch(JsonException){return new(AcceptanceKind.Unknown,[]);}
    }
    internal string Wire()
    {
        var options=new JsonSerializerOptions{Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
        var rows=new List<string>();int used=2;
        foreach(var x in Checks){
            var row=JsonSerializer.Serialize(new{userQuote=x.Quote,suggestedCheck=x.Check},options);
            if(used+row.Length+1>900)break;
            rows.Add(row);used+=row.Length+1;
        }
        return "["+string.Join(",",rows)+"]";
    }
}
