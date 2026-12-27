using Canterlot.Studio;
using ConexyAI.Configuration;
using ConexyAI.Contract;
using ConexyAI.Model;
using ConexyAI.Service;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Text;
using System.Text.Json;
using System.Net;

// The real pinned Conexy serializer + route + conversation adapter, never a provider call.
var jpeg=Convert.FromBase64String(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"fixture.jpg.b64")));
var picture=new TurnPicture(Guid.NewGuid().ToString("N"),Convert.ToBase64String(jpeg));
const string model="deepseek-flash";var origin=new Uri("https://api.deepseek.com/v1");
picture.Validate(origin.AbsoluteUri,model);
var messages=await LocalServices.History(null,[new ChatMessage("user","old message"),new ChatMessage("assistant","old reply")],picture:picture).BuildRequestAsync(
    new ConversationContext(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),"test only","describe photo",Incognito:true));
var transport=new Inspect(picture.Jpeg,model,origin);
using var http=new HttpClient(transport);
var llm=new ConexyLlmClient(http,NullLogger<ConexyLlmClient>.Instance,Options.Create(new AiUpstreamOptions()),LocalServices.Hub(_=>{}),LocalServices.Routes(origin,model,"fixture-not-a-key"));
var answer=await llm.SendChatAsync(ConexyModelType.ConexyCoder,messages,[]);
if(answer.Message.Text!="captured"||!transport.Matched)throw new Exception("Picture wire path failed");
Console.WriteLine("OK captured exact JPEG data URL on current message with real Conexy serializer; earlier messages remained text-only. No API connection.");
sealed class Inspect(string b64,string model,Uri origin):HttpMessageHandler{
    public bool Matched;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel){
        if(req.RequestUri!.AbsoluteUri!=origin.AbsoluteUri+"/chat/completions")throw new Exception("Wrong route");
        var raw=JsonDocument.Parse(await req.Content!.ReadAsStringAsync(cancel)).RootElement;
        var list=raw.GetProperty("messages").EnumerateArray().ToArray();var current=list[^1];var parts=current.GetProperty("content").EnumerateArray().ToArray();
        if(raw.GetProperty("model").GetString()!=model||list[..^1].Any(m=>m.GetProperty("content").ValueKind!=JsonValueKind.String)||current.GetProperty("role").GetString()!="user"||parts.Length!=2||parts[0].GetProperty("text").GetString()!="describe photo"||parts[1].GetProperty("image_url").GetProperty("url").GetString()!="data:image/jpeg;base64,"+b64)throw new Exception("Incorrect multimodal payload");
        Matched=true;return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("""{"choices":[{"message":{"role":"assistant","content":"captured"},"finish_reason":"stop"}],"usage":{"total_tokens":4}}""",Encoding.UTF8,"application/json")};
    }
}
