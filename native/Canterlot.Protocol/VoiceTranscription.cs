using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Canterlot.Studio;
public static class VoiceTranscription {
    public const string Destination="https://api.deepseek.com/v1/tools/asr";
    public static bool Supports(string profile)=>profile.TrimEnd('/') is "https://api.deepseek.com" or "https://api.deepseek.com/v1";
    public static async Task<string?> FromPcmAsync(string profile,string key,byte[] pcm, Func<string,string,bool> confirm,CancellationToken cancel,HttpMessageHandler? testTransport=null){
        if(!Supports(profile)||string.IsNullOrWhiteSpace(key)||key.Any(char.IsControl))throw new ArgumentException("Для этого режима нужен ключ официального API DeepSeek.");
        if(pcm.Length is <2 or >1920000||pcm.Length%2!=0)throw new ArgumentException("Запись должна длиться не более 60 секунд.");
        int seconds=(pcm.Length+31999)/32000;
        cancel.ThrowIfCancellationRequested();
        if(!confirm("Отправить запись в DeepSeek?", $"Будет отправлен только записанный звук ({seconds} сек.) в {Destination}. DeepSeek выставляет плату по длительности аудио. Весь чат и файлы не отправляются. Результат появится в черновике. Отмена удаляет запись без отправки."))return null;
        cancel.ThrowIfCancellationRequested();
        using var wav=new MemoryStream(44+pcm.Length);
        using(var writer=new BinaryWriter(wav,Encoding.UTF8,true)){
            writer.Write("RIFF"u8);writer.Write(36+pcm.Length);writer.Write("WAVEfmt "u8);writer.Write(16);writer.Write((short)1);
            writer.Write((short)1);writer.Write(16000);writer.Write(32000);writer.Write((short)2);writer.Write((short)16);
            writer.Write("data"u8);writer.Write(pcm.Length);writer.Write(pcm);
        }
        wav.Position=0;
        using var client=new HttpClient(testTransport??new SocketsHttpHandler{AllowAutoRedirect=false,UseProxy=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(10),MaxResponseHeadersLength=16}){Timeout=TimeSpan.FromSeconds(50),MaxResponseContentBufferSize=65536};
        using var request=new HttpRequestMessage(HttpMethod.Post,Destination);request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
        var form=new MultipartFormDataContent();request.Content=form;
        var audio=new StreamContent(wav);audio.Headers.ContentType=new MediaTypeHeaderValue("audio/wav");form.Add(audio,"file","voice.wav");
        using var reply=await client.SendAsync(request,cancel);
        if(!reply.IsSuccessStatusCode)throw new InvalidOperationException($"DeepSeek не распознал запись (HTTP {(int)reply.StatusCode}). Повторная отправка не выполнялась.");
        using var json=JsonDocument.Parse(await reply.Content.ReadAsStringAsync(cancel));
        if(!json.RootElement.TryGetProperty("text",out var field)||field.ValueKind!=JsonValueKind.String||field.GetString()?.Trim() is not {Length:>0 and <=12000} text)throw new InvalidOperationException("DeepSeek не вернул текст.");
        return text;
    }
}
