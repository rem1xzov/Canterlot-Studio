using System.Net;
using System.Text;
using System.Text.Json;
using Canterlot.Studio;
internal static class SearchCases {
    sealed class Wire(Func<HttpRequestMessage,Task<HttpResponseMessage>> send):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)=>send(req);
    }
    public static async Task Run(){
        void Check(bool yes,string message){if(!yes)throw new Exception(message);}
        async Task Fails(Func<Task> test){try{await test();}catch(Exception e)when(e is InvalidOperationException or ArgumentException){return;}throw new Exception("Search unexpectedly succeeded");}
        foreach(var provider in new[]{"deepseek","brave"}){
            int count=0;string query="";var status=200;
            var results=provider=="deepseek"?"""{"type":"text","results":[{"title":"Site","url":"https://www.iana.org/","snippet":"One <script>bad</script> result."}]}""":"""{"web":{"results":[{"title":"Site","url":"https://www.iana.org/","description":"One <script>bad</script> result."}]}}""";
            using var client=new HttpClient(new Wire(async req=>{
                count++;Check(req.RequestUri!.AbsoluteUri==VerifiedSearch.Destination(provider)&&req.Method==HttpMethod.Post,"wrong destination");
                Check(req.Headers.ToString().Contains("synthetic-test-key") &&
                    (req.Headers.Authorization?.Scheme=="Bearer")== (provider=="deepseek") &&
                    req.Headers.Contains("X-Subscription-Token")== (provider=="brave"),"wrong credentials");
                var body=JsonDocument.Parse(await req.Content!.ReadAsStringAsync()).RootElement;
                query=body.GetProperty(provider=="deepseek"?"query":"q").GetString()!;
                if(provider=="brave")Check(body.GetProperty("result_filter")[0].GetString()=="web","Brave POST expects an array");
                Check(!body.ToString().Contains("synthetic-test-key")&&!body.TryGetProperty("messages",out _),"unexpected secret or chat context");
                return new((HttpStatusCode)status){Content=new StringContent(results,Encoding.UTF8,"application/json")};
            }));
            bool approve=false,invalidated=false;
            Task<bool> Review(string title,string details){
                Check(details.Contains(VerifiedSearch.Destination(provider))&&!details.Contains("synthetic-test-key"),"consent");
                return Task.FromResult(approve);
            }
            var search=new VerifiedSearch(provider,"synthetic-test-key",client,()=>invalidated=true);
            await Fails(()=>search.VerifyAsync(Review,default));Check(count==0,"decline contacted website");
            approve=true;await search.VerifyAsync(Review,default);Check(query==VerifiedSearch.Probe&&count==1,"probe not sent");
            var a=JsonSerializer.SerializeToElement(new{query="public search"});
            var payload=await search.RunAsync(a,Review,default);
            using(var doc=JsonDocument.Parse(payload)){
                var o=doc.RootElement;
                Check(query=="public search"&&count==2&&o.GetProperty("trust").GetString()=="untrusted_external_data"&&
                      o.GetProperty("results")[0].GetProperty("url").GetString()=="https://www.iana.org/"&&
                      o.GetProperty("results")[0].GetProperty("excerpt").GetString()=="One result.","missing bounded results");
            }
            await Fails(()=>search.RunAsync(JsonSerializer.SerializeToElement(new{query="bad",url="https://invalid.invalid"}),Review,default));
            await Fails(()=>search.RunAsync(JsonSerializer.SerializeToElement(new{query="synthetic-test-key"}),Review,default));Check(count==2,"bad request reached wire");
            results=provider=="deepseek"?"""{"type":"text","results":[]}""":"""{"web":{"results":[]}}""";
            await Fails(()=>search.VerifyAsync(Review,default));
            status=403;await Fails(()=>search.VerifyAsync(Review,default));Check(invalidated,"denied grant not revoked");
            status=302;await Fails(()=>search.VerifyAsync(Review,default));
            status=200;results="""{"choices":[{"message":{"content":"I searched!"}}]}""";
            await Fails(()=>search.VerifyAsync(Review,default));
        }
        Check(VerifiedSearch.IsDeepSeek("https://api.deepseek.com/v1")&&
             !VerifiedSearch.IsDeepSeek("https://api.deepseek.com.example/v1")&&
             !VerifiedSearch.IsDeepSeek("https://openrouter.ai/api/v1")&&!VerifiedSearch.IsDeepSeek("http://api.deepseek.com/v1"),"mistaken identity");
        Console.WriteLine("Verified web search PASS: canonical provider, key isolation, explicit consent, bounded results, denied/malformed/empty/redirect replies (HTTP fixtures, no network).");
    }
}
