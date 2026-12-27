using Canterlot.Studio;
using System.Text;
static void Must(bool yes,string label){if(!yes)throw new Exception(label);Console.WriteLine("OK "+label);}
static void Reject(Action a){try{a();}catch(ArgumentException){return;}throw new Exception("accepted invalid item");}
const string endpoint="https://api.openai.com/v1", model="gpt-4.1-mini";var box=new ComposerFiles();box.Bind("s1");
byte[] b=Encoding.UTF8.GetBytes("Живой текст");
box.AddText("file","notes.txt",b);b[0]=0;
var chip=box.Chips().Single();
Must(chip.Id.Length==32 && chip.Kind=="file" && chip.Bytes==21 && chip.Preview==null,"immutable text snapshot and metadata chip");
string seen="";var wire=await box.PrepareAsync("question",endpoint,model,"",(t,d)=>{seen=d;return Task.FromResult(true);},default);
Must(seen.Contains(endpoint)&&seen.Contains("Живой текст")&&wire.Prompt.Contains("Живой текст")&&!wire.Prompt.Contains(chip.Id),"preview matches exact recipient/content and wire does not contain local path/token");
try{await box.PrepareAsync("?",endpoint,model,null,(_,_)=>Task.FromResult(false),default);throw new Exception("cancellation accepted");}catch(ArgumentException){}
Must(box.HasItems,"declined snapshot stays editable and no send");
Reject(()=>box.AddText("file",".env",b));Reject(()=>box.AddText("file","config.txt","password=one-two-three"u8.ToArray()));Reject(()=>box.AddText("file","binary.txt",[0xff,0xff]));Reject(()=>box.AddText("file","a.txt",new byte[24100]));Reject(()=>box.AddText("skill","not-skill.md","yes"u8.ToArray()));
box.AddText("skill","SKILL.md","read only"u8.ToArray());box.AddText("code","Program.cs","// code"u8.ToArray());
Must(box.Chips().Length==3,"explicit file, code and skill reads");box.Remove(chip.Id);Must(box.Chips().Length==2,"chip removal");
box.Bind("s2");Must(!box.HasItems,"changing recipient/session discards all staged items");
box.AddText("file","a.txt",Encoding.UTF8.GetBytes(new string('a',6400)));Reject(()=>box.AddText("file","b.txt","!"u8.ToArray()));box.Clear();
Must(TurnPicture.Supports("https://api.deepseek.com/v1","deepseek-flash")&&!TurnPicture.Supports("https://api.deepseek.com/v1","deepseek-pro"),"DeepSeek Flash explicitly supports vision; unknown models fail closed");
byte[] boundary=[255,216,255,224,0,2,255,217]; // validation of wire bounds, not decoded/normalized bitmap
Reject(()=>box.AddPicture("a.jpg",boundary,"https://api.deepseek.com/v1",model));
Reject(()=>box.AddPicture("a.jpg",boundary,"https://api.openai.com.example/v1",model));
Reject(()=>box.AddPicture("a.jpg",boundary,endpoint,"unknown-vision"));
box.AddPicture("a.jpg",boundary,endpoint,model);
var p=await box.PrepareAsync("See photo",endpoint,model,null,(_,d)=>Task.FromResult(d.Contains("a.jpg")),default);
Must(p.Picture!=null&&box.Chips().Single().Preview=="data:image/jpeg;base64,"+p.Picture.Jpeg&&!p.Prompt.Contains(p.Picture.Jpeg),"detached typed picture, preview and no base64 in text/history");
try{await box.PrepareAsync("?",endpoint,"text-only",null,(_,_)=>throw new Exception("must refuse before review"),default);throw new Exception("wrong model accepted");}catch(ArgumentException){}
box.Clear();
var empty=await box.PrepareAsync("Привет",endpoint,model,null,(_,_)=>throw new Exception("no review required"),default);
Must(empty.Prompt=="Привет"&&empty.Picture==null,"no phantom attachments on next request");
var asr=new AsrWire();
var no=await VoiceTranscription.FromPcmAsync("https://api.deepseek.com/v1","fixture",new byte[32000],(_,d)=>{Must(d.Contains("1 сек.")&&d.Contains(VoiceTranscription.Destination)&&d.Contains("плату"),"audio consent describes duration, destination, charge");return false;},default,asr);
Must(no==null&&asr.Calls==0,"declined audio never sent");
var yes=await VoiceTranscription.FromPcmAsync("https://api.deepseek.com/v1","fixture",new byte[32000],(_,_)=>true,default,asr);
Must(yes=="привет"&&asr.Calls==1,"verified ASR multipart + optional Russian draft");
try{await VoiceTranscription.FromPcmAsync("https://api.deepseek.com.other/v1","fixture",new byte[32],(_,_)=>throw new Exception("wrong host prompted"),default,new AsrWire());throw new Exception("wrong profile");}catch(ArgumentException){}
sealed class AsrWire:HttpMessageHandler {
 public int Calls;
 protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel){
    Calls++;if(req.Method!=HttpMethod.Post||req.RequestUri?.AbsoluteUri!=VoiceTranscription.Destination||req.Headers.Authorization?.Parameter!="fixture")throw new Exception("wrong destination or key");
    var part=((MultipartFormDataContent)req.Content!).Single();
    if(part.Headers.ContentDisposition?.Name?.Trim('"')!="file"||part.Headers.ContentType?.MediaType!="audio/wav")throw new Exception("wrong audio type");
    var wav=await part.ReadAsByteArrayAsync(cancel);
    if(wav.Length!=32044||!wav.AsSpan(0,4).SequenceEqual("RIFF"u8)||!wav.AsSpan(8,8).SequenceEqual("WAVEfmt "u8)||BitConverter.ToUInt16(wav,20)!=1||BitConverter.ToUInt16(wav,22)!=1||BitConverter.ToInt32(wav,24)!=16000||BitConverter.ToUInt16(wav,34)!=16||BitConverter.ToInt32(wav,40)!=32000)throw new Exception("invalid PCM WAV");
    return new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent("""{"text":"привет","duration_ms":1000}""")};
 }
}
