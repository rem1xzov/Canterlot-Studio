static async Task Check(string name,string key,int status,string? error=null){
    var p=Providers.All.Single(x=>x.Name==name);
    try{
        var models=await Providers.Models(p.Address,key,new Stub(request=>{
            if(request.RequestUri!.AbsoluteUri!=(p.Catalog??p.Address+"/models"))throw new Exception("URL");
            if(name=="Anthropic"){
                if(request.Headers.Authorization!=null||request.Headers.GetValues("x-api-key").Single()!=key||!request.Headers.Contains("anthropic-version"))throw new Exception("Anthropic auth");
            }else if(request.Headers.Authorization?.Parameter!=(key==""?null:key))throw new Exception("Bearer auth");
            if(status==0)throw new Exception("Unexpected network request");
            return new((System.Net.HttpStatusCode)status){Content=new StringContent("""{"data":[{"id":"test"}]}""")};
        }));
        if(error!=null||models.Single()!="test")throw new Exception(name);
    }catch(ArgumentException e)when(error!=null&&e.Message.Contains(error)){}
}
await Check("OpenAI","",0,"ключ");
await Check("OpenAI","bad",401,"401");
await Check("OpenRouter","",200);
foreach(var p in Providers.All.Where(p=>p.Cli==null))await Check(p.Name,p.Key?"fake":"",200);
Console.WriteLine("Passed provider catalog and authorization checks. Codex detected: "+(Subscription.Locate("codex")!=null));
if(args.Contains("--public"))
    foreach(var p in Providers.All.Where(x=>x.Name is "OpenRouter" or "OpenCode" or "OpenCode Go")){
        try{Console.WriteLine($"{p.Name} {(await Providers.Models(p.Address,"")).Length}");}
        catch(Exception ex){Console.WriteLine(p.Name+" "+ex.Message);}
    }
sealed class Stub(Func<HttpRequestMessage,HttpResponseMessage> respond):HttpMessageHandler{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)=>Task.FromResult(respond(request));
}
