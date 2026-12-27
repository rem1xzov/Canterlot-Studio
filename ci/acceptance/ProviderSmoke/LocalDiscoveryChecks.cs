using System.Net;
using System.Text;
using System.Text.Json;

internal static class LocalDiscoveryChecks
{
    static void Check(bool ok,string msg) { if(!ok) throw new Exception(msg); }
    static HttpResponseMessage Reply(string json,HttpStatusCode status=HttpStatusCode.OK) =>
        new(status){Content=new StringContent(json,Encoding.UTF8,"application/json")};
    const string Tags = """{"models":[{"model":"local:7b","capabilities":["completion"]},{"name":"idle:1b"},{"name":"idle:1b"},{"name":"embedding","capabilities":["embedding"]},{"model":"remote-pro:cloud"},{"model":"alias:latest","remote_host":"https://ollama.com"},{"model":"another-alias","remote_model":"remote-id"}]}""";
    const string Lm = """{"models":[{"type":"llm","key":"model-file","loaded_instances":[{"id":"my-running-instance"}]},{"type":"llm","key":"on-disk","loaded_instances":[]},{"type":"embedding","key":"embedding"}]}""";
    const string Llama = """{"object":"list","data":[{"id":"local/llama.gguf","owned_by":"llamacpp","architecture":{"output_modalities":["text"]}},{"id":"embedding","owned_by":"llamacpp","architecture":{"output_modalities":["embedding"]}}]}""";
    static HttpResponseMessage Fixture(HttpRequestMessage req) {
        var url=req.RequestUri!;
        Check(req.Method==HttpMethod.Get && url.Scheme=="http" && url.Host=="127.0.0.1" &&
            req.Headers.Authorization==null && !req.Headers.Contains("Cookie") && !req.Headers.Contains("x-api-key"),"Discovery outside policy");
        return (url.Port,url.AbsolutePath) switch {
            (11434,"/api/tags")=>Reply(Tags), (11434,"/api/ps")=>Reply("""{"models":[{"model":"local:7b"}]}"""),
            (1234,"/api/v1/models")=>Reply(Lm), (8080,"/v1/models")=>Reply(Llama),
            _=>throw new Exception("Unexpected discovery request: "+url)
        };
    }
    static async Task<LocalModelService[]> Probe(Func<HttpRequestMessage,HttpResponseMessage> respond) {
        using var client=new HttpClient(new Stub(respond));
        return await LocalModelDiscovery.DiscoverAsync(client,default);
    }
    internal static async Task Run() {
        var results=await Probe(Fixture);
        Check(results.All(s=>s.Status=="ready" && s.Models.Count>0) && results.Length==3,"Not all runtimes available");
        Check(results[0].Models.SequenceEqual([new("my-running-instance",true),new("on-disk",false)]),"LM Studio instances, embeddings and JIT");
        Check(results[1].Models.SequenceEqual([new("local:7b",true),new("idle:1b",false)]),"Ollama duplicates, cloud refs, embeddings or loaded status");
        Check(results[2].Models.SequenceEqual([new("local/llama.gguf",null)]),"llama.cpp must preserve opaque model IDs; unknown residency stays unknown");
        var states=await Probe(req=>req.RequestUri!.Port switch {
            1234=>Reply("",HttpStatusCode.Unauthorized), 11434=>Reply("""{"models":[]}"""),
            8080=>Reply("""{"data":[{"owned_by":"other","id":"cloud/model"}]}"""),_=>throw new Exception()
        });
        Check(states.Select(r=>r.Status).SequenceEqual(["auth","empty","unsupported"]),"Wrong status for auth, empty, wrong server");
        states=await Probe(req=>(req.RequestUri!.Port,req.RequestUri.AbsolutePath) switch {
            (1234,"/api/v1/models")=>Reply("",HttpStatusCode.NotFound),
            (1234,"/api/v0/models")=>Reply("""{"data":[{"id":"older","type":"vlm","state":"loaded"}]}"""),
            (11434,"/api/tags")=>Reply(Tags), (11434,"/api/ps")=>Reply("malformed"),
            _=>Reply("wrong")
        });
        Check(states[0].Models.Single()==new DiscoveredModel("older",true) && states[1].Models.All(m=>m.Loaded is null) &&
            states[2].Status=="unsupported","Legacy, optional residency or invalid JSON");
        states=await Probe(req=>Reply("["+new string('x',1_048_576)+"]"));
        Check(states.All(s=>s.Status=="unsupported"),"Oversize response must be rejected");
        states=await Probe(_=>throw new HttpRequestException(HttpRequestError.ConnectionError,"offline"));
        Check(states.All(s=>s.Status=="offline"),"Offline distinctions");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try {using var client=new HttpClient(new Stub(Fixture)); await LocalModelDiscovery.DiscoverAsync(client,cancel.Token);throw new Exception("Cancellation ignored");}
        catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
        var unchanged=await Probe(Fixture);
        Check(unchanged[1].Models.Count==2,"Refresh after failure");
        Console.WriteLine("Passed local model discovery: fixed loopback catalogs, exact IDs, filters, residency, statuses, caps and cancellation.");
    }
    // Optional real-runtime check. No keys, prompt, generation, automatic startup or downloads.
    internal static async Task Installed(string expected) {
        var services=await LocalModelDiscovery.DiscoverAsync();
        Console.WriteLine(JsonSerializer.Serialize(services,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        Check(services.Any(s=>s.Status=="ready" && s.Models.Any(m=>m.Id==expected)),"Expected model not discovered");
    }
}
