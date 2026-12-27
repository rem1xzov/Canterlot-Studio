using System.Globalization;
using System.Text;
namespace Canterlot.Studio;

// A cursor belongs to one previously read version of one project file in this turn.
// Offsets are 0-based line numbers. Cursors are character positions in the sanitized,
// LF-normalized representation; data never gets mistaken for our continuation footer.
internal sealed partial class WorkspaceTools
{
    readonly Dictionary<string,int> nextPage=new(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
    ToolResult Page(string path,string raw,int offset,int lineLimit,string? cursor)
    {
        var text=filter.Clean(raw).Replace("\r\n","\n");
        int start=0,line=0;
        if(!string.IsNullOrEmpty(cursor)){
            if(offset!=0 || !int.TryParse(cursor,NumberStyles.None,CultureInfo.InvariantCulture,out start) ||
                start.ToString(CultureInfo.InvariantCulture)!=cursor || !nextPage.TryGetValue(path,out var expected) ||
                start!=expected || !observed.TryGetValue(path,out var prior) || prior!=raw)
                return new("Курсор устарел или не был выдан для этого файла. Начните чтение с offset=0.",true);
            line=text.AsSpan(0,start).Count('\n');
        }else{
            for(;line<offset;line++){
                int nl=text.IndexOf('\n',start);
                if(nl<0)return new("Указанное смещение за концом файла.",true);
                start=nl+1;
            }
        }
        var body=new StringBuilder();int i=start;var first=line;
        var lineCount=text.AsSpan().Count('\n')+1;
        // Leave headroom for prefix numbers, continuation footer and model's own tool wrappers.
        const int cap=6600;int rows=0;
        do{
            if(body.Length>cap-20)break;
            int nl=text.IndexOf('\n',i);int lineEnd=nl<0?text.Length:nl;
            int take=Math.Min(lineEnd-i,cap-body.Length-18);
            if(take>0 && i+take<text.Length && char.IsHighSurrogate(text[i+take-1]) && char.IsLowSurrogate(text[i+take]))take--;
            if(take==0 && lineEnd>i)break;
            body.Append(line+1).Append(": ").Append(text.AsSpan(i,take)).Append('\n');rows++;
            i+=take;
            if(i<lineEnd)break;
            if(nl<0)break;
            i++;line++;
        }while(rows<lineLimit && i<text.Length);
        bool hasNext=i<text.Length;
        if(hasNext)nextPage[path]=i;else nextPage.Remove(path);
        observed[path]=raw;
        string next=hasNext?"; дальше: cursor=\""+i.ToString(CultureInfo.InvariantCulture)+"\"":"";
        return new($"{lineCount} lines total\n{body}\n[... строки {first+1}–{Math.Min(lineCount,first+rows)} из {lineCount}{next} ...]");
    }
}
