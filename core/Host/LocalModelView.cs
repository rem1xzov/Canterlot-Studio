using System.Text.Json;
using System.Text.Json.Nodes;
using ConexyAI.Contract;
using ConexyAI.Model;
using ConexyAI.Service;

// A per-request projection, not a history rewrite. Auditing, the UI, reasoning fields,
// tool/result pairings and authoritative local tool outputs remain intact.
internal sealed class LocalModelView(IConexyLlmClient inner) : IConexyLlmClient
{
    internal static List<ChatMessage> Messages(List<ChatMessage> source)
    {
        if(source.Count<2)return source;
        var seen=new Dictionary<string,int>(StringComparer.Ordinal);
        List<ChatMessage>? changed=null;
        int later=0;
        for(var i=source.Count-1;i>=0;i--){
            var m=source[i];
            if(m.Role!="tool")continue;
            ++later;
            if(m.Content is not string {Length:>=512} body)continue;
            if(!seen.TryAdd(body,later)){
                // Reference by distance, not untrusted tool ID. The anchor is guaranteed
                // to be present in THIS request as full text, even after upstream compaction.
                (changed??=new(source))[i]=m with{Content=$"[Duplicate tool output. Identical verbatim text in tool result {later-seen[body]} position(s) later.]"};
            }
        }
        return changed??source;
    }
    // Local tools share an upstream schema, but not a remote server or background
    // service. Keep the real supported arguments and stable order, not claims about
    // the upstream sandbox. No model-specific, benchmark-specific or task heuristics.
    static readonly IReadOnlyDictionary<string,string> Descriptions=new Dictionary<string,string>{
        ["bash"]="Run one foreground command in the project after user review. Not a sandbox. Use for project tests/builds; use file tools for source.",
        ["read"]="Read project text before editing. To continue, pass its returned cursor.",
        ["edit"]="Replace one exact, unique fragment of a previously read file. Preserve whitespace.",
        ["write"]="Create a file or deliberately replace its entire content. Review is required.",
        ["grep"]="Find content by pattern in project text. Narrow with glob or path.",
        ["glob"]="Find paths by glob inside the project, including ** patterns.",
        ["workspace_list_files"]="List project files below an optional directory."
    };
    internal static List<object>? Tools(List<object>? tools)
    {
        if(tools==null || tools.Count==0)return tools;
        var projected=new List<object>(tools.Count);
        foreach(var schema in tools){
            var tool=JsonSerializer.SerializeToNode(schema);
            if(tool?["function"] is JsonObject f && f["name"]?.GetValue<string>() is { } name && Descriptions.TryGetValue(name,out var description)){
                f["description"]=description;
                if(name=="bash" && f["parameters"]?["properties"] is JsonObject p){
                    p.Remove("timeout_seconds");p.Remove("run_in_background");
                    if(p.ContainsKey("description"))p["description"]!["description"]="Brief reason for the command.";
                }
                projected.Add(tool);
            }else projected.Add(schema);
        }
        return projected;
    }
    public Task<LlmChatResult> SendChatAsync(ConexyModelType modelType,List<ChatMessage> messages,List<object> tools,string? reasoningEffort=null,Guid? taskId=null,CancellationToken ct=default,LlmRoute? route=null)
        =>inner.SendChatAsync(modelType,Messages(messages),Tools(tools)!,reasoningEffort,taskId,ct,route);
    public IAsyncEnumerable<StreamDelta> StreamChatAsync(List<ChatMessage> messages,ConexyModelType modelType,string? reasoningEffort=null,List<object>? tools=null,string? toolChoice=null,Guid? taskId=null,CancellationToken ct=default,LlmRoute? route=null)
        =>inner.StreamChatAsync(Messages(messages),modelType,reasoningEffort,Tools(tools),toolChoice,taskId,ct,route);
}
