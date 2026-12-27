using Canterlot.Studio;
using System.Net;
using System.Text;
using System.Text.Json;

internal static class GroundedCases
{
    sealed class Wire(Func<HttpRequestMessage,Task<HttpResponseMessage>> send):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)=>send(req);
    }
    // A provider-shaped fixture represents actual search metadata, never a successful text-only answer.
    public static async Task Run(){
        void Check(bool yes,string message){if(!yes)throw new Exception(message);}
        async Task Fails(Func<Task> test){try{await test();}catch(InvalidOperationException){return;}throw new Exception("Verification unexpectedly succeeded");}
        foreach(var provider in new[]{"openai","anthropic","xai","openrouter"}){
            string response=provider=="anthropic"?
              """{"stop_reason":"end_turn","usage":{"server_tool_use":{"web_search_requests":1}},"content":[{"type":"web_search_tool_result","content":[{"type":"web_search_result","url":"https://www.iana.org/","title":"IANA","encrypted_content":"never expose"}]},{"type":"text","text":"IANA example domains","citations":[{"type":"web_search_result_location","url":"https://www.iana.org/","title":"IANA","cited_text":"Example domains."}]}]}""":
              """{"status":"completed","usage":{"server_tool_use_details":{"web_search_requests":1}},"output":[{"type":"web_search_call","status":"completed"},{"type":"message","role":"assistant","status":"completed","content":[{"type":"output_text","text":"IANA example domains [1]","annotations":[{"type":"url_citation","url":"https://www.iana.org/","title":"IANA","start_index":20,"end_index":23}]}]}]}""";
            int calls=0,published=0;bool approve=false,invalidated=false;
            using var client=new HttpClient(new Wire(async req=>{
                calls++;
                Check(req.RequestUri!.AbsoluteUri==VerifiedSearch.Destination(provider)&&req.Method==HttpMethod.Post,"wrong destination");
                bool anthropic=provider=="anthropic";
                Check(anthropic?req.Headers.GetValues("x-api-key").Single()=="synthetic-key-123"&&req.Headers.Contains("anthropic-version"):req.Headers.Authorization?.Parameter=="synthetic-key-123","wrong auth");
                var text=await req.Content!.ReadAsStringAsync();
                var body=JsonDocument.Parse(text).RootElement;
                Check(body.GetProperty("model").GetString()=="fixture-model","wrong bound model");
                Check(!text.Contains("synthetic-key-123")&&!text.Contains("transcript")&&!text.Contains("project")&&text.Contains(VerifiedSearch.Probe),"context leak");
                Check(body.GetProperty("tools").GetArrayLength()==1&&body.GetProperty("tools")[0].GetProperty("type").GetString()==(anthropic?"web_search_20250305":provider=="openrouter"?"openrouter:web_search":"web_search"),"wrong web tool");
                return new(HttpStatusCode.OK){Content=new StringContent(response,Encoding.UTF8,"application/json")};
            }));
            var search=new VerifiedSearch(provider,"synthetic-key-123",client,()=>invalidated=true,"fixture-model",rows=>{published++;Check(rows.Count==1&&rows[0].url=="https://www.iana.org/","invalid visible citation");});
            Task<bool> Review(string title,string detail){
                Check(detail.Contains(VerifiedSearch.Probe)&&detail.Contains("fixture-model")&&detail.Contains(VerifiedSearch.Destination(provider))&&!detail.Contains("synthetic-key-123"),"missing reviewed details");
                return Task.FromResult(approve);
            }
            await Fails(()=>search.VerifyAsync(Review,default));Check(calls==0,"decline contacted API");
            approve=true;await search.VerifyAsync(Review,default);Check(calls==1&&published==0,"probe published");
            var arg=JsonSerializer.SerializeToElement(new{query=VerifiedSearch.Probe});
            var result=await search.RunAsync(arg,Review,default);Check(result.Contains("untrusted_external_data")&&result.Contains("https://www.iana.org/")&&!result.Contains("never expose")&&published==1,"missing structured source");
            // A plain completion with links is not an entitlement to search.
            response="""{"status":"completed","output":[{"type":"message","role":"assistant","status":"completed","content":[{"type":"output_text","text":"https://www.iana.org/","annotations":[{"type":"url_citation","url":"https://www.iana.org/","title":"IANA"}]}]}]}""";
            await Fails(()=>search.VerifyAsync(Review,default));
            Check(!invalidated,"ordinary malformed response revoked credential");
        }
        Check(VerifiedSearch.NativeProvider("https://api.openai.com/v1")=="openai"&&VerifiedSearch.NativeProvider("https://api.x.ai/v1")=="xai"&&VerifiedSearch.NativeProvider("https://api.anthropic.com/v1")=="anthropic"&&VerifiedSearch.NativeProvider("https://openrouter.ai/api/v1")=="openrouter"&&
            VerifiedSearch.NativeProvider("https://api.openai.com.evil.example/v1")==""&&VerifiedSearch.NativeProvider("https://generativelanguage.googleapis.com/v1beta/openai")==""&&VerifiedSearch.NativeProvider("https://opencode.ai/inference/openai/v1")=="","wrong native provider resolution");
        foreach(var u in new[]{"https://localhost/a","https://127.0.0.1/a","https://foo.internal/a","https://user@www.iana.org","http://www.iana.org","https://www.iana.org:8443","https://www.iana.org/%0a"})
            Check(!VerifiedSearch.SourceUrl(u,out _),"unsafe URL");
        Check(VerifiedSearch.SourceUrl("https://www.iana.org/?q=test#part",out _),"valid public citation refused");
        Console.WriteLine("Grounded provider contract PASS: OpenAI Responses, Anthropic Messages, xAI Responses, OpenRouter Exa; positive provider metadata, exact endpoint/key/model, no chat leak, refusal and fake citation rejection (HTTP fixtures only).");
    }
}
