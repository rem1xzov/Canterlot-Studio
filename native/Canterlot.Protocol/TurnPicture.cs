namespace Canterlot.Studio;

// A reviewed, bounded, metadata-free JPEG, not an arbitrary pathname or URL.
// Enforce the identical destination policy at both ends of the desktop/core pipe.
public sealed record TurnPicture(string Id, string Jpeg) {
    public const int Limit = 160 * 1024;
    public static bool Supports(string endpoint, string model) =>
        (endpoint.TrimEnd('/') is "https://api.deepseek.com/v1" or "https://api.deepseek.com") && model is ("deepseek-flash" or "deepseek-v4-flash-vision-exp") ||
        endpoint.TrimEnd('/')=="https://api.openai.com/v1" &&
        model is "gpt-4.1" or "gpt-4.1-2025-04-14" or "gpt-4.1-mini" or "gpt-4.1-mini-2025-04-14"
              or "gpt-4.1-nano" or "gpt-4.1-nano-2025-04-14" or "gpt-4o-mini" or "gpt-4o-mini-2024-07-18";
    public void Validate(string endpoint,string model) {
        if (!Supports(endpoint,model)) throw new ArgumentException("Для этой модели передача изображений не подтверждена. Уберите фото или выберите совместимую модель OpenAI или DeepSeek Flash.");
        if (!Guid.TryParseExact(Id,"N",out _) || string.IsNullOrEmpty(Jpeg) || Jpeg.Length>((Limit+2)/3)*4) throw new InvalidDataException("Некорректное изображение.");
        var bytes=Convert.FromBase64String(Jpeg);
        if (bytes.Length is <4 or >Limit || bytes[0]!=255 || bytes[1]!=216 || bytes[^2]!=255 || bytes[^1]!=217)
            throw new InvalidDataException("Некорректное изображение.");
    }
}
