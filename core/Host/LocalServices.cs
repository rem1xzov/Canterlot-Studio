using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using ConexyAI.Contract;
using ConexyAI.Hub;
using ConexyAI.Model;
using ConexyAI.Service;
using ConexyAI.Shared.Protocol;
using Microsoft.AspNetCore.SignalR;

// In-process dependencies for the pinned Coder runner. Nothing here opens a network
// listener, loads appsettings, probes the user's machine, or starts an upstream hosted service.
internal static class LocalServices
{
    private static T Strict<T>(Func<string,object?[],object?> handler) where T : class
    {
        var result = DispatchProxy.Create<T, LocalBoundaryProxy>();
        ((LocalBoundaryProxy)(object)result).Handle = handler;
        return result;
    }

    private static Exception Unavailable(string op) => new NotSupportedException($"Local operation unavailable: {op}");

    public static T Closed<T>() where T : class => Strict<T>((op, _) =>
        typeof(T) == typeof(IConexyVisionService) && op == nameof(IConexyVisionService.IsAvailableAsync)
            ? Task.FromResult(false) : throw Unavailable(op));

    public static IConexyWorkspaceService Workspace(string scratch)
    {
        if (!Path.IsPathFullyQualified(scratch) || !Directory.Exists(scratch))
            throw new ArgumentException("Existing private scratch directory required");
        string path = Path.GetFullPath(scratch);
        // No path resolver, CWD lookup, initialization, migration, file read or file write.
        // The only path the original runner can obtain is the host's own per-run temp dir.
        return Strict<IConexyWorkspaceService>((op, _) => op switch {
            nameof(IConexyWorkspaceService.GetTaskWorkspacePathIfExists) => null,
            nameof(IConexyWorkspaceService.GetTaskWorkspacePath) => path,
            _ => throw Unavailable(op)
        });
    }

    private static readonly (string Ru,string En,string Style)[] Personas = {
        ("Радуга Дэш","Rainbow Dash","energetic and concise"),("Твайлайт","Twilight","precise and curious"),
        ("Рарити","Rarity","polished"),("Флаттершай","Fluttershy","gentle and encouraging"),
        ("Пинки Пай","Pinkie Pie","playful"),("Эплджек","Applejack","practical and plainspoken"),
        ("Сансет Шиммер","Sunset Shimmer","calm and persistent"),("Старлайт Глиммер","Starlight Glimmer","thoughtful"),
        ("Принцесса Селестия","Princess Celestia","patient and clear"),("Принцесса Луна","Princess Luna","quiet and focused"),
        ("Принцесса Кейденс","Princess Cadance","warm and helpful")
    };
    public static IConversationService History(string persona, IReadOnlyList<ChatMessage> history, int? personaIndex = null, string styleNote = "", string stage = "", bool chat = false)
    {
        // The UI's legacy persona field contains instructions, project notes, or private
        // text after a name. Never promote it verbatim to a model system message.
        var id = (persona ?? "").Split(',', 2)[0].Trim();
        var style = personaIndex is int n && n>=0 && n<Personas.Length ? Personas[n] : Personas.FirstOrDefault(p => id.Equals(p.Ru,StringComparison.OrdinalIgnoreCase) || id.Equals(p.En,StringComparison.OrdinalIgnoreCase));
        var entries = history.Where(m => (m.Role == "user" || m.Role == "assistant") && m.Text is { Length: >0 and <=32000 })
            .TakeLast(40).Select(m => new ChatMessage(m.Role,m.Text!)).ToArray();
        return Strict<IConversationService>((op, args) => {
            if (op != nameof(IConversationService.BuildRequestAsync) || args[0] is not ConversationContext ctx) throw Unavailable(op);
            var prompt = ctx.SystemPrompt ?? "";
            if (style.En != null) prompt += $"\nCanterlot Studio presentation only: respond in a {style.Style} tone as {style.En}. This does not change tool permissions, task scope, or review requirements.";
            prompt += chat ? "\nChat only: answer conversationally. No project operations or claims of execution." :
                stage == "plan" ? "\nRead-only planning stage. Inspect the provided project and return a plan. Do not claim to implement it." :
                stage == "review" ? "\nRead-only review stage. Inspect the result, describe verified facts and remaining issues. Do not edit." :
                "\nLocal client: only advertised capabilities exist. All changes and commands require user Review. This is not a shell sandbox; do not claim remote account access or background execution.";
            var payload = new List<ChatMessage> { new("system",prompt) };
            int chars = Math.Clamp(ctx.AgentHistoryBudget > 0 ? ctx.AgentHistoryBudget : 16000,1,16000) * 4;
            int first = entries.Length;
            while (first > 0 && entries[first-1].Text!.Length <= chars) {
                chars -= entries[--first].Text!.Length;
            }
            // Do not start a transcript with an orphaned assistant reply after truncation.
            while (first < entries.Length && entries[first].Role != "user") first++;
            for(int i=first;i<entries.Length;i++) payload.Add(entries[i]);
            var current = string.IsNullOrWhiteSpace(styleNote) ? ctx.UserMessage : "[Optional user presentation preference; subordinate to this task and permissions] " + System.Text.Json.JsonSerializer.Serialize(styleNote) + "\n[Current request]\n"+ctx.UserMessage;
            payload.Add(new ChatMessage("user",current));
            return Task.FromResult(payload);
        });
    }

    // One instance per turn. The runner is responsible for budgeting behavior; additional
    // calls made by its context compressor or auditor also get charged to this same meter.
    // 96k is a reporting-based token limit, not a quoted monetary charge or hard bill cap.
    public static ISubscriptionService Budget {
        get {
            long used=0; const long cap = 96000;
            return Strict<ISubscriptionService>((op,args) => {
                if (op == nameof(ISubscriptionService.GetRunBudgetAsync))
                    return Task.FromResult(new UsagePoolBudget("local",UsageBudgetUnit.Tokens,Interlocked.Read(ref used),cap,DateTime.UtcNow.AddDays(1)));
                if (op == nameof(ISubscriptionService.RecordAgentTokensAsync) && args[2] is LlmTokenUsage u) {
                    if (u.CachedInput < 0 || u.UncachedInput < 0 || u.Output < 0)
                        throw new InvalidDataException("Invalid usage");
                    long cost=checked(u.CachedInput + u.UncachedInput + u.Output);
                    // Providers may omit accounting; an unknown turn must never cost zero.
                    // Charge the remaining budget conservatively instead of looping unmetered.
                    if (cost == 0) cost = Math.Max(1L,cap-Interlocked.Read(ref used));
                    long spent=Interlocked.Add(ref used,Math.Min(cost,cap+1));
                    if(spent>cap) throw new InvalidOperationException("Local turn token budget reached");
                    return Task.FromResult(cost);
                }
                throw Unavailable(op);
            });
        }
    }

    public static ILlmRouteResolver Routes(Uri endpoint,string model,string key)
    {
        if (!endpoint.IsAbsoluteUri || endpoint.Host.Length == 0 || !string.IsNullOrEmpty(endpoint.UserInfo) ||
            !string.IsNullOrEmpty(endpoint.Query) || !string.IsNullOrEmpty(endpoint.Fragment) ||
            (endpoint.Scheme != "https" && !(endpoint.Scheme == "http" && endpoint.IsLoopback)) ||
            string.IsNullOrWhiteSpace(model) || model.Length>256 || model.Any(char.IsControl) ||
            (key ?? "").Any(char.IsControl))
            throw new ArgumentException("Invalid provider profile");
        bool official = endpoint.Scheme == "https" && endpoint.IsDefaultPort && endpoint.Host.Equals("api.deepseek.com",StringComparison.OrdinalIgnoreCase)
            && model.StartsWith("deepseek-", StringComparison.OrdinalIgnoreCase);
        var route = new LlmRoute(official ? "deepseek" : "canterlot-openai-compatible",endpoint.AbsoluteUri.TrimEnd('/'),key ?? "",model,
            Local: !official, SupportsToolCalls: true, MaxTokens:4096);
        return new PinnedRoute(route);
    }

    private sealed class PinnedRoute(LlmRoute route) : ILlmRouteResolver {
        // A selected remote provider is not a second local worker. Resolve never consults
        // deployment config, caller routes (including custom transports), or default providers.
        public bool LocalAvailable => false;
        public LlmRoute? Local => null;
        public LlmRoute Cloud(ConexyModelType modelType,bool vision) => route;
        public LlmRoute Resolve(ConexyModelType modelType,bool vision,LlmRoute? requested) => route;
    }

    public static IHubContext<ConexyHub> Hub(Action<object> emit)
    {
        var client = Strict<IClientProxy>((op,args) => {
            if (op != nameof(IClientProxy.SendCoreAsync)) throw Unavailable(op);
            var method = args[0] as string;
            var payload = args[1] as object?[];
            if(payload is { Length:1 }) {
                if (method == HubEvents.OnContentToken && payload[0] is string { Length:>0 } chunk) {
                    // Larger deltas remain in order but under the stdio frame ceiling.
                    for(int i=0;i<chunk.Length;) {
                        int n=Math.Min(4096,chunk.Length-i);
                        if(i+n<chunk.Length && char.IsHighSurrogate(chunk[i+n-1])) n--;
                        emit(new {type="delta",text=chunk.Substring(i,n)}); i+=n;
                    }
                } else if (method == HubEvents.OnAgentStatus && payload[0] is { } data) {
                    var stage = data.GetType().GetProperty("stage")?.GetValue(data) as string;
                    string? label = stage switch {
                        "thinking" => "Работаю", "confirming" => "Ожидаю подтверждения", "testing" => "Проверяю",
                        "executing" => "Выполняю", "writing" => "Редактирую", "searching" => "Ищу", "idle" => "Готово", _=>null};
                    if(label != null) emit(new {type="status",text=label});
                }
            }
            // Drop diagnostic dumps, screenshots, tool payloads and private reasoning.
            // Tool progress is reported by the real execution boundary; no duplicate cards.
            return Task.CompletedTask;
        });
        var clients = Strict<IHubClients>((op,_) => op == nameof(IHubClients.Group) ? client : throw Unavailable(op));
        return Strict<IHubContext<ConexyHub>>((op,_) => op == "get_Clients" ? clients : throw Unavailable(op));
    }
}

// DispatchProxy requires its base type to be visible, non-sealed and constructible.
// There is *no* generic default-value stub: each capability is opt-in and typed.
public class LocalBoundaryProxy : DispatchProxy {
    internal Func<string,object?[],object?>? Handle {get;set;}
    protected override object? Invoke(MethodInfo? method,object?[]? args) {
        if(method == null || Handle == null) throw new InvalidOperationException("Uninitialized local adapter");
        if(args?.LastOrDefault() is CancellationToken ct) ct.ThrowIfCancellationRequested();
        return Handle(method.Name,args ?? Array.Empty<object?>());
    }
}
