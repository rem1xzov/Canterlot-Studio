using System.Net;
using System.Text;
using System.Text.Json;
using Canterlot.Studio;
static void Check(bool success,string msg){if(!success)throw new Exception(msg);}
static JsonElement J(object value)=>JsonSerializer.SerializeToElement(value);
static void Deny(Action call){try{call();}catch(InvalidOperationException){return;}throw new Exception("Allowed invalid input.");}
static async Task DenyAsync(Func<Task<string>> call){try{await call();}catch(InvalidOperationException){return;}throw new Exception("Allowed invalid input.");}

foreach(var address in new[]{"8.8.8.8","93.184.216.34","2606:4700:4700::1111","2001:4860:4860::8888"})
    Check(StudioWeb.IsPublicAddress(IPAddress.Parse(address)), "Public IPv4/IPv6 refused "+address);
foreach(var address in new[]{"0.1.1.1","10.0.0.2","127.0.0.1","100.64.10.2","169.254.169.254","172.16.0.4","192.0.0.9","192.0.2.1","192.88.99.1","192.168.3.1","198.18.6.1","198.51.100.1","203.0.113.1","224.0.0.1","255.255.255.255","::","::1","fc00::1","fe80::1","::ffff:8.8.8.8","ff02::1","64:ff9b::808:808","2002:0808:0808::1","2001::1","2001:db8::1","3fff::1"})
    Check(!StudioWeb.IsPublicAddress(IPAddress.Parse(address)), "Nonpublic/special allowed "+address);
foreach(var url in new[]{"http://example.org","https://127.0.0.1","https://2130706433","https://0x7f000001","https://0177.1","https://[::1]","https://local.test","https://foo.internal","https://a.localhost","https://example.org:444/a","https://user:pass@example.org","https://example.org?x=1","https://example.org/a#x","https://example.org\\evil","https://example.org./","https://%65xample.org","https://example.org/%0A","https://example.org/%E2%80%AE","https://example.org/a b"})
    Deny(()=>StudioWeb.PublicUrl(url));
Check(StudioWeb.PublicUrl("https://example.org:443/a%20b").Host=="example.org", "Public url");
Check(StudioWeb.WikiRequest("en", "a&b").Query.Contains("srsearch=a%26b") &&
      StudioWeb.WikiRequest("ru", "русский").Host=="ru.wikipedia.org", "Wiki pinned query");
Deny(()=>StudioWeb.WikiRequest("all","query"));

var sample="<head><title>head hidden</title></head><body><h1>Heading</h1><p>Hello &amp; world</p><!-- secret --><script>hidden1</script><style>hidden2</style><template><svg>hidden3</svg></template><img src=\"https://example.org/fetch\"><p>Visible only</p><div attr=\" > hidden attr\">more</div></body>";
var visible=StudioWeb.ClearHtml(sample);
Check(visible.Contains("Heading")&&visible.Contains("Hello & world")&&visible.Contains("Visible only")&&visible.Contains("more"), "Text extraction");
Check(!visible.Contains("hidden")&&!visible.Contains("secret")&&!visible.Contains("example.org"), "Hidden fragments removed");
var wiki=Encoding.UTF8.GetBytes("""{"query":{"search":[{"title":"Topic page","snippet":"test <span>result</span> &amp; more","url":"https://ignored.invalid"}, {"title":"Second topic","snippet":"s"}]}}""");
using(var result=JsonDocument.Parse(StudioWeb.ParseWiki("en",wiki))){
    var obj=result.RootElement;
    Check(obj.GetProperty("trust").GetString()=="untrusted_external_data", "Missing trust classification");
    Check(obj.GetProperty("provider").GetString()=="Wikipedia/en", "Provider classification");
    Check(obj.GetProperty("results")[0].GetProperty("url").GetString()=="https://en.wikipedia.org/wiki/Topic_page", "Untrusted search url not replaced");
}
using(var result=JsonDocument.Parse(StudioWeb.ParsePage(new Uri("https://example.org/"), new StudioWeb.Download(Encoding.UTF8.GetBytes(sample),"text/html",null), 12))){
    var obj=result.RootElement;
    Check(obj.GetProperty("text").GetString()!.Length<=12 && obj.GetProperty("url").GetString()=="https://example.org/", "Page bounds/provenance");
}
Deny(()=>StudioWeb.ParsePage(new Uri("https://example.org/"),new StudioWeb.Download(new byte[256001],"text/plain","utf-8"),1));
Deny(()=>StudioWeb.ParsePage(new Uri("https://example.org/"),new StudioWeb.Download([1],"application/pdf",null),1));
int reviews=0;
Task<bool> Decline(string action,string text){
    reviews++;
    Check(text.Contains("wikipedia.org") || text.Contains("https://example.org/"), "Review lacked destination");
    return Task.FromResult(false);
}
await DenyAsync(()=>StudioWeb.RunAsync("web_search",J(new{query="язык и тест"}),Decline,CancellationToken.None));
await DenyAsync(()=>StudioWeb.RunAsync("fetch_web_page",J(new{url="https://example.org/"}),Decline,CancellationToken.None));
Check(reviews==2,"Review for each operation");
await DenyAsync(()=>StudioWeb.RunAsync("fetch_web_page",J(new{url="https://127.0.0.1/"}),Decline,CancellationToken.None));
await DenyAsync(()=>StudioWeb.RunAsync("web_search",J(new{query="bad",endpoint="https://example.org"}),Decline,CancellationToken.None));
await DenyAsync(()=>StudioWeb.RunAsync("web_search",J(new{query="bad\u202e"}),Decline,CancellationToken.None));
Check(reviews==2,"Malformed operation prompted for permission");
using (var cts=new CancellationTokenSource(20)){
    var waiting = new TaskCompletionSource<bool>();
    try{await StudioWeb.RunAsync("web_search",J(new{query="normal query"}),(_,_)=>waiting.Task,cts.Token);throw new Exception("Cancel not observed");}
    catch(OperationCanceledException){}
}
Console.WriteLine("Web source contract: public address filters, canonical URL, pinned Wiki query, parsed text/provenance limits, individual consent, cancellation PASS (no network)");
await SearchCases.Run();
await GroundedCases.Run();
