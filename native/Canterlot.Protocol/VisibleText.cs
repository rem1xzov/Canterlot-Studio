using System.Text;
using System.Text.RegularExpressions;
namespace Canterlot.Studio;
internal sealed partial class VisibleText(string key)
{
    [GeneratedRegex(@"(?im)^.*\b(?:api[_-]?key|password|passwd|secret|authorization|access[_-]?token|token)\s*[""']?\s*[:=].*$|\b(?:Bearer\s+|sk-|gh[pousr]_|github_pat_|AKIA)[a-zA-Z0-9_./+=-]{12,}")]
    private static partial Regex Credentials();
    [GeneratedRegex(@"(?is)-----BEGIN [^-]*PRIVATE KEY-----.*?(?:-----END [^-]*PRIVATE KEY-----|\z)")]
    private static partial Regex PrivateKey();
    public string Clean(string text) => Credentials().Replace(PrivateKey().Replace(string.IsNullOrEmpty(key)?text:text.Replace(key,"[redacted]",StringComparison.Ordinal),"[redacted]"),"[redacted]");
    public bool Sensitive(string text) => text!=Clean(text);
}

/// <summary>Do not display incomplete lines, multiline private key material, or model-private tags across stream chunks.</summary>
internal sealed partial class VisibleStream(VisibleText filter,Action<string> emit)
{
    [GeneratedRegex(@"</?(?:think|thinking|reasoning|analysis)(?:\s[^>]*)?>",RegexOptions.IgnoreCase)]
    private static partial Regex Hidden();
    readonly StringBuilder accepted=new(), pending=new(); int hidden,count; bool pem;
    public void Append(string s){if((count+=s.Length)>256000)throw new InvalidDataException("Слишком длинный ответ.");pending.Append(s);while(true){var text=pending.ToString();var i=text.IndexOf('\n');if(i<0)break;Line(text[..(i+1)]);pending.Remove(0,i+1);}}
    void Line(string line){
        var b=new StringBuilder();int start=0;
        foreach(Match m in Hidden().Matches(line)){if(hidden==0)b.Append(line,start,m.Index-start);hidden=m.Value.StartsWith("</",StringComparison.Ordinal)?Math.Max(0,hidden-1):hidden+1;start=m.Index+m.Length;}
        if(hidden==0)b.Append(line[start..]); var s=b.ToString();if(s.Length==0)return;
        if(s.Contains("-----BEGIN",StringComparison.Ordinal)&&s.Contains("PRIVATE KEY-----",StringComparison.Ordinal))pem=true;
        if(pem){if(s.Contains("-----END",StringComparison.Ordinal)&&s.Contains("PRIVATE KEY-----",StringComparison.Ordinal))pem=false;return;}
        var safe=filter.Clean(s);if(safe.Length>0){accepted.Append(safe);emit(safe);}
    }
    public string Finish(){if(pending.Length!=0){Line(pending.ToString());pending.Clear();}return accepted.ToString();}
    public static string Canonical(string text,VisibleText f){var stream=new VisibleStream(f,_=>{});stream.Append(text);return stream.Finish();}
}
