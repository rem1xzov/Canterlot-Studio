using System.Text.Json;
using System.Text.RegularExpressions;

namespace Canterlot.Studio;

// A check receipt is deliberately narrower than "the shell exited 0". This is a
// reporting classifier, not shell authorization. Unknown commands/reporters still
// run through the normal Review flow; they simply can't substitute for a missing final.
internal static class ProjectTestCommand
{
    const RegexOptions Flags=RegexOptions.Multiline | RegexOptions.CultureInvariant;
    static readonly Regex NodeSummary=new(@"^(?:# |ℹ )tests ([0-9]+)\n(?:# |ℹ )suites [0-9]+\n(?:# |ℹ )pass ([0-9]+)\n(?:# |ℹ )fail 0\n(?:# |ℹ )cancelled 0\n(?:# |ℹ )skipped 0\n(?:# |ℹ )todo 0$",Flags);
    static readonly Regex DotNetSummary=new(@"^Passed!\s+- Failed:\s*0, Passed:\s*([0-9]+), Skipped:\s*0, Total:\s*([0-9]+)(?:,.*)?$",Flags);
    static readonly Regex PySummary=new(@"^=+ ([1-9][0-9]*) passed(?: in |, [0-9]+ warnings? in )[0-9.]+s =+$|^([1-9][0-9]*) passed in [0-9.]+s$",Flags);
    static readonly Regex CargoSummary=new(@"^test result: ok\. ([0-9]+) passed; 0 failed; 0 ignored; 0 measured; 0 filtered out;.*$",Flags);
    static readonly Regex GoPass=new(@"^--- PASS: \S+ \([0-9.]+s\)$",Flags);

    internal static bool TryIdentify(JsonElement args,out string command){
        command="";
        if(args.ValueKind!=JsonValueKind.Object || !args.TryGetProperty("command",out var c) || c.ValueKind!=JsonValueKind.String)return false;
        var text=c.GetString()!;
        if(text.Length>80||text.Any(char.IsControl))return false;
        command=string.Join(' ',text.Split(' ',StringSplitOptions.RemoveEmptyEntries));
        return command is "node --test" or "npm test" or "npm run test" or "yarn test" or "pnpm test" or "dotnet test" or "pytest" or "pytest -q" or "cargo test" or "go test -v ./...";
    }

    internal static bool Passed(JsonElement args,string output,bool error,bool executed){
        if(error||!executed||!TryIdentify(args,out var command))return false;
        var text=output.Replace("\r\n","\n");
        if(!text.StartsWith("exit 0\n",StringComparison.Ordinal) || text.Contains("[вывод сокращён]",StringComparison.Ordinal))return false;
        switch(command){
            case "dotnet test":{
                var rows=text.Split('\n').Where(l=>l.StartsWith("Passed!",StringComparison.Ordinal)||l.StartsWith("Failed!",StringComparison.Ordinal)).ToArray();
                return rows.Length>0 && rows.All(row=>EqualPositive(DotNetSummary.Match(row)));
            }
            case "pytest" or "pytest -q": return PySummary.IsMatch(text);
            case "cargo test":{
                var rows=text.Split('\n').Where(l=>l.StartsWith("test result:",StringComparison.Ordinal)).ToArray();
                return rows.Length>0 && rows.All(row=>CargoSummary.IsMatch(row)) && rows.Any(row=>Positive(CargoSummary.Match(row).Groups[1].Value));
            }
            case "go test -v ./...":return GoPass.IsMatch(text) && !text.Contains("--- SKIP:",StringComparison.Ordinal) && !text.Contains("[no tests to run]",StringComparison.Ordinal);
            default:{var matches=NodeSummary.Matches(text);return matches.Count==1 && EqualPositive(matches[0]);}
        }
    }
    static bool EqualPositive(Match m)=>m.Success&&Positive(m.Groups[1].Value)&&m.Groups[1].Value==m.Groups[2].Value;
    static bool Positive(string value)=>int.TryParse(value,out int n)&&n>0;
}
