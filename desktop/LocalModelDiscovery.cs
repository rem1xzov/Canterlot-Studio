using System.Net;
using System.Text.Json;

internal sealed record DiscoveredModel(string Id, bool? Loaded);
internal sealed record LocalModelService(string Name, string Endpoint, string Status, IReadOnlyList<DiscoveredModel> Models);

// Explicitly enumerate runtime catalogs. A file on disk is not a running chat service.
// No caller-provided endpoints, keys, downloads, executable launch, filesystem or LAN scan.
internal static class LocalModelDiscovery
{
    internal enum Runtime { Ollama, LmStudio, LlamaCpp }
    internal sealed record RuntimeSpec(Runtime Kind, string Name, int Port)
    {
        internal string Endpoint => $"http://127.0.0.1:{Port}/v1";
    }
    internal static IReadOnlyList<RuntimeSpec> Defaults { get; } =
        [new(Runtime.LmStudio, "LM Studio", 1234), new(Runtime.Ollama, "Ollama", 11434), new(Runtime.LlamaCpp, "llama.cpp", 8080)];

    const int MaxBody = 1024 * 1024, MaxModels = 128;
    static readonly TimeSpan Deadline = TimeSpan.FromSeconds(2);
    static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
        ConnectTimeout = Deadline, MaxResponseHeadersLength = 16, PooledConnectionLifetime = TimeSpan.FromMinutes(1)
    }) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = MaxBody };

    // The test seam only changes the transport; destinations remain the three known loopback ports.
    internal static Task<LocalModelService[]> DiscoverAsync(CancellationToken cancel = default) =>
        DiscoverAsync(Client, cancel);
    internal static Task<LocalModelService[]> DiscoverAsync(HttpClient client, CancellationToken cancel) =>
        Task.WhenAll(Defaults.Select(runtime => ProbeAsync(runtime, client, cancel)));

    static async Task<LocalModelService> ProbeAsync(RuntimeSpec runtime, HttpClient client, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(Deadline);
        LocalModelService Result(string status, IEnumerable<DiscoveredModel>? rows = null) =>
            new(runtime.Name, runtime.Endpoint, status, rows?.ToArray() ?? []);
        async Task<JsonDocument> Get(string path) {
            var url = new Uri(new Uri(runtime.Endpoint), path);
            using var res = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            res.EnsureSuccessStatusCode();
            if (res.Content.Headers.ContentLength > MaxBody) throw new InvalidDataException();
            await res.Content.LoadIntoBufferAsync(MaxBody, limit.Token);
            return JsonDocument.Parse(await res.Content.ReadAsByteArrayAsync(limit.Token),
                new JsonDocumentOptions { MaxDepth = 32 });
        }
        try {
            IEnumerable<DiscoveredModel> models;
            switch(runtime.Kind) {
                case Runtime.Ollama: {
                    using var tags = await Get("/api/tags");
                    var installed = OllamaRows(tags.RootElement).Distinct(StringComparer.Ordinal).Take(MaxModels).ToArray();
                    HashSet<string>? loaded = null;
                    if (installed.Length != 0) {
                        try {
                            using var running = await Get("/api/ps");
                            loaded = OllamaRows(running.RootElement).ToHashSet(StringComparer.Ordinal);
                        } catch(Exception e) when (CatalogError(e) && !cancel.IsCancellationRequested) {
                            // Older versions might not report residency; the installed catalog is still valid.
                        }
                    }
                    models = installed.Select(id => new DiscoveredModel(id, loaded?.Contains(id)));
                    break;
                }
                case Runtime.LmStudio: {
                    try {
                        using var data = await Get("/api/v1/models");
                        models = LmStudioRows(data.RootElement, false).ToArray();
                    } catch(HttpRequestException e) when(e.StatusCode == HttpStatusCode.NotFound) {
                        using var data = await Get("/api/v0/models");
                        models = LmStudioRows(data.RootElement, true).ToArray();
                    }
                    break;
                }
                default: {
                    using var data = await Get("/v1/models");
                    models = LlamaCppRows(data.RootElement).ToArray();
                    break;
                }
            }
            cancel.ThrowIfCancellationRequested();
            var ordered = models.DistinctBy(m => m.Id, StringComparer.Ordinal)
                .OrderByDescending(m => m.Loaded == true).ThenBy(m => m.Id, StringComparer.Ordinal)
                .Take(MaxModels).ToArray();
            return Result(ordered.Length == 0 ? "empty" : "ready", ordered);
        } catch(OperationCanceledException) when (!cancel.IsCancellationRequested) {
            return Result("offline");
        } catch(HttpRequestException e) {
            return Result(e.StatusCode switch {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "auth",
                null when e.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError => "offline",
                _ => "unsupported"
            });
        } catch(Exception e) when (e is IOException or JsonException or InvalidDataException) {
            return Result("unsupported");
        }
    }

    static bool CatalogError(Exception e) =>
        e is HttpRequestException or JsonException or InvalidDataException or IOException or OperationCanceledException;
    static bool Field(JsonElement obj,string key,out JsonElement value) {
        value=default;
        return obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out value);
    }
    static string? Str(JsonElement obj,string key) =>
        Field(obj,key,out var v) && v.ValueKind==JsonValueKind.String ? v.GetString() : null;
    static JsonElement.ArrayEnumerator Rows(JsonElement root,string key) =>
        Field(root,key,out var a) && a.ValueKind==JsonValueKind.Array ? a.EnumerateArray() : throw new InvalidDataException();
    static bool ValidId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length<=240 && !id.Any(char.IsControl) && id.Trim()==id;
    static bool MissingFlag(JsonElement obj,string key,string flag) =>
        Field(obj,key,out var list) && list.ValueKind==JsonValueKind.Array &&
        !list.EnumerateArray().Any(x=>x.ValueKind==JsonValueKind.String && x.GetString()==flag);

    static IEnumerable<string> OllamaRows(JsonElement root) {
        foreach(var row in Rows(root,"models")) {
            string? id=Str(row,"model")??Str(row,"name");
            if (!ValidId(id) || !string.IsNullOrEmpty(Str(row,"remote_host")) ||
                !string.IsNullOrEmpty(Str(row,"remote_model")) ||
                id!.EndsWith(":cloud", StringComparison.OrdinalIgnoreCase) || id.EndsWith("-cloud", StringComparison.OrdinalIgnoreCase) ||
                id.Contains("-cloud:",StringComparison.OrdinalIgnoreCase) || MissingFlag(row,"capabilities","completion")) continue;
            yield return id;
        }
    }
    static IEnumerable<DiscoveredModel> LmStudioRows(JsonElement root, bool legacy) {
        foreach(var row in Rows(root,legacy?"data":"models")) {
            if(Str(row,"type") is not ("llm" or "vlm")) continue;
            string? id=Str(row,legacy?"id":"key");
            if (!ValidId(id)) continue;
            if(legacy) {
                var state=Str(row,"state");
                yield return new(id!,state switch { "loaded" => true, "not-loaded" => false, _ => null });
            } else if (Field(row,"loaded_instances",out var instances) && instances.ValueKind==JsonValueKind.Array) {
                var ids=instances.EnumerateArray().Select(i=>Str(i,"id")).Where(ValidId).ToArray();
                if (ids.Length==0) yield return new(id!,false);
                else foreach(var instanceId in ids) yield return new(instanceId!,true);
            } else yield return new(id!,null);
        }
    }
    static IEnumerable<DiscoveredModel> LlamaCppRows(JsonElement root) {
        var rows=Rows(root,"data").ToArray();
        // 8080 is used by many unrelated servers. Catalog shape alone does not establish a llama.cpp runtime.
        if(rows.Length>0 && !rows.Any(r=>Str(r,"owned_by") is "llamacpp" or "llama.cpp")) throw new InvalidDataException();
        foreach(var row in rows) {
            var id=Str(row,"id");
            if(!ValidId(id) || Str(row,"owned_by") is not ("llamacpp" or "llama.cpp") ||
                Field(row,"architecture",out var arch) && MissingFlag(arch,"output_modalities","text")) continue;
            bool? resident = Field(row,"status",out var status) ? Str(status,"value") switch {
                "loaded" => true, "unloaded" => false, _ => (bool?)null
            } : null;
            yield return new(id!,resident);
        }
    }
}
