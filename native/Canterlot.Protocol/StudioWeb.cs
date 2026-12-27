using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography.X509Certificates;

namespace Canterlot.Studio;

/// <summary>One-shot, user-reviewed, text-only sources. No credentials, browser or general network proxy.</summary>
internal static class StudioWeb
{
    internal const int MaxBodyBytes = 256_000;
    private const int PageChars = 8_500;
    private const int ResultChars = 10_000;
    private static readonly SemaphoreSlim DnsSlots = new(2, 2);
    private static readonly JsonSerializerOptions Json = new() {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // The delegate must return a real, affirmative human confirmation of the displayed operation.
    // The caller must also have enabled and advertised the corresponding tool for this turn.
    public static async Task<string> RunAsync(string name, JsonElement args,
        Func<string, string, Task<bool>> review, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(review);
        ct.ThrowIfCancellationRequested();
        if (args.ValueKind != JsonValueKind.Object)
            throw Refused("Invalid web tool arguments.");
        Uri url;
        bool search;
        int cap = PageChars;
        string? lang = null;
        switch (name)
        {
            case "web_search":
                Fields(args, "query");
                var query = StringArg(args, "query", 400, leadingSpaceAllowed: true);
                // Encyclopedia lookup is not general internet search. Pick one of two fixed
                // endpoints; model input cannot influence the destination or another API argument.
                lang = query.Any(c => c >= '\u0400' && c <= '\u052f') ? "ru" : "en";
                url = WikiRequest(lang, query);
                search = true;
                if (!await review("Web search",
                    "Send this exact query to Wikipedia (" + lang.ToUpperInvariant() +
                    "). The returned data will be shared with the active model.\n\nDestination: https://" +
                    url.IdnHost + "/w/api.php\nQuery: " + query).WaitAsync(ct))
                    throw Refused("Web search declined.");
                break;
            case "fetch_web_page":
                Fields(args, "url", "max_chars");
                url = PublicUrl(StringArg(args, "url", 2048));
                if (args.TryGetProperty("max_chars", out var limit))
                {
                    if (!limit.TryGetInt32(out int n) || n < 1 || n > 40000)
                        throw Refused("Invalid page text limit.");
                    cap = Math.Min(cap, n);
                }
                search = false;
                if (!await review("Read public page",
                    "Read this exact public HTTPS address. The returned data will be shared with the active model. " +
                    "No redirects, credentials or subresources.\n\n" + url.AbsoluteUri).WaitAsync(ct))
                    throw Refused("Page reading declined.");
                break;
            default:
                throw Refused("Unsupported web tool.");
        }

        // No DNS, sockets, retries or network activity until after the approval.
        ct.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            var data = await DownloadAsync(url, search, deadline.Token);
            var result = search
                ? ParseWiki(lang!, data.Bytes)
                : ParsePage(url, data, cap);
            deadline.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw Refused("Web source timed out.");
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException
            or IOException or JsonException or DecoderFallbackException)
        {
            // Diagnostics may contain addresses, response text or other sensitive material.
            // Never quote transport exceptions to a model or put arbitrary server errors in logs.
            throw Refused("Web source unavailable.");
        }
    }

    private static InvalidOperationException Refused(string reason) => new(reason);

    private static void Fields(JsonElement args, params string[] allowed)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in args.EnumerateObject())
            if (!allowed.Contains(p.Name, StringComparer.Ordinal) || !seen.Add(p.Name))
                throw Refused("Invalid web tool arguments.");
    }

    private static string StringArg(JsonElement args, string name, int maximum, bool leadingSpaceAllowed = false)
    {
        if (!args.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.String)
            throw Refused("Invalid web tool arguments.");
        string value = item.GetString()!;
        // Reject controls, Unicode format/bidi marks, and malformed scalar values that would hide
        // or alter what a reviewer sees. Ordinary spaces are OK in a search query.
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximum || !VisibleInput(value) ||
            (!leadingSpaceAllowed && value.Any(char.IsWhiteSpace)))
            throw Refused("Unsupported characters in web tool arguments.");
        return value;
    }

    internal static bool VisibleInput(string value)
    {
        foreach (var rune in value.EnumerateRunes())
        {
            var kind = Rune.GetUnicodeCategory(rune);
            if (kind is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate or UnicodeCategory.OtherNotAssigned ||
                rune.Value == 0xfffd)
                return false;
        }
        return true;
    }

    internal static Uri WikiRequest(string lang, string query)
    {
        if (lang is not ("ru" or "en")) throw Refused("Unsupported encyclopedia.");
        return new Uri("https://" + lang + ".wikipedia.org/w/api.php?action=query&list=search&srsearch=" +
                       Uri.EscapeDataString(query) + "&srlimit=5&srprop=snippet&format=json&formatversion=2");
    }

    internal static Uri PublicUrl(string source)
    {
        const string message = "Only named public HTTPS documents on port 443, without credentials, queries or fragments, are supported.";
        if (source.Length is < 1 or > 2048 || !VisibleInput(source) || source.Any(char.IsWhiteSpace) ||
            source.IndexOfAny(['?', '#', '\\']) >= 0 ||
            !source.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(source, UriKind.Absolute, out var url))
            throw Refused(message);
        // Verify the raw authority as well as Uri's parsed host, so parser normalizations and
        // alternate numeric address syntax cannot turn a purported hostname into something else.
        int slash = source.IndexOf('/', 8);
        var authority = source[8..(slash == -1 ? source.Length : slash)];
        string host = url.IdnHost.ToLowerInvariant();
        if (url.Scheme != "https" || url.Port != 443 || !string.IsNullOrEmpty(url.UserInfo) ||
            url.HostNameType != UriHostNameType.Dns || host.Length > 253 ||
            !(authority.Equals(host, StringComparison.OrdinalIgnoreCase) ||
              authority.Equals(host + ":443", StringComparison.OrdinalIgnoreCase)))
            throw Refused(message);
        var labels = host.Split('.');
        if (labels.Length < 2 || labels[^1].Length < 1 || !AsciiLetter(labels[^1][0]) ||
            labels.Any(l => l.Length is < 1 or > 63 || l[0] == '-' || l[^1] == '-' ||
                            l.Any(c => !(AsciiLetter(c) || c is >= '0' and <= '9' || c == '-'))) ||
            new[] { ".localhost", ".local", ".internal", ".home.arpa", ".test", ".invalid", ".onion" }
                .Any(suffix => host.EndsWith(suffix, StringComparison.Ordinal)))
            throw Refused(message);

        // Review shows the canonical request actually sent; refuse escaped/invisible path
        // controls as well as raw controls.
        if (!VisibleInput(Uri.UnescapeDataString(url.AbsolutePath)))
            throw Refused(message);
        return url;
    }

    private static bool AsciiLetter(char c) => (c is >= 'a' and <= 'z') || (c is >= 'A' and <= 'Z');

    internal static bool IsPublicAddress(IPAddress address)
    {
        byte[] b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            int a=b[0], n=b[1], o=b[2];
            return a is > 0 and < 224 && a is not (10 or 127) &&
                !(a == 100 && n is >= 64 and <= 127) &&
                !(a == 169 && n == 254) &&
                !(a == 172 && n is >= 16 and <= 31) &&
                !(a == 192 && ((n == 0 && o is 0 or 2) ||
                                (n == 88 && o == 99) || n == 168)) &&
                !(a == 198 && (n is 18 or 19 || (n == 51 && o == 100))) &&
                !(a == 203 && n == 0 && o == 113);
        }
        if (address.AddressFamily != AddressFamily.InterNetworkV6 ||
            address.ScopeId != 0 || address.IsIPv4MappedToIPv6)
            return false;
        // Conservative IPv6 global-unicast only, excluding special-purpose 2001::/23,
        // documentation, 6to4 and other translation/transition ranges.
        return (b[0] & 0xE0) == 0x20 &&
            !(b[0] == 0x20 && b[1] == 0x01 &&
                  (b[2] <= 0x01 || (b[2] == 0x0d && b[3] == 0xb8))) &&
            !(b[0] == 0x20 && b[1] == 0x02) &&
            !(b[0] == 0x3f && b[1] == 0xff && (b[2] & 0xf0) == 0);
    }

    internal sealed record Download(byte[] Bytes, string Mime, string? Charset);

    private static async Task<Download> DownloadAsync(Uri url, bool search, CancellationToken ct)
    {
        // DNS is only used once, after consent, for the exact canonical hostname.
        // A mixed public/private DNS answer is rejected wholesale.
        IPAddress[] answers = await ResolveAsync(url.IdnHost, ct);
        if (answers.Length == 0 || answers.Length > 32 || answers.Any(a => !IsPublicAddress(a)))
            throw Refused("No exclusively public source address.");

        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            Credentials = null,
            PreAuthenticate = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            MaxResponseHeadersLength = 32,
            // Do not fetch alternate intermediate certificates/CRLs via URLs supplied by a
            // peer certificate. Keep normal trust-chain and hostname validation with OS roots;
            // this requires a server to supply its chain or use available intermediates.
            SslOptions = new System.Net.Security.SslClientAuthenticationOptions
            {
                CertificateChainPolicy = new X509ChainPolicy
                {
                    DisableCertificateDownloads = true,
                    RevocationMode = X509RevocationMode.NoCheck,
                    VerificationFlags = X509VerificationFlags.NoFlag
                }
            },
            // Even the actual socket never resolves the hostname again. HttpClient still sees
            // the reviewed hostname in its URI and performs normal SNI/certificate verification.
            ConnectCallback = async (context, token) =>
            {
                if (context.DnsEndPoint.Port != 443 ||
                    !context.DnsEndPoint.Host.Equals(url.IdnHost, StringComparison.OrdinalIgnoreCase))
                    throw Refused("Unreviewed source destination.");
                foreach (var address in answers.Distinct())
                {
                    token.ThrowIfCancellationRequested();
                    var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(address, 443), token);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (SocketException) { socket.Dispose(); }
                    catch { socket.Dispose(); throw; }
                }
                throw Refused("Web source unavailable.");
            }
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Get, url)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        request.Headers.UserAgent.ParseAdd("CanterlotStudio/0.1 (interactive reviewed text reader)");
        request.Headers.AcceptEncoding.ParseAdd("identity");
        request.Headers.Accept.ParseAdd(search ? "application/json" :
            "text/html,application/xhtml+xml,text/plain,text/markdown");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if ((int)response.StatusCode is >= 300 and < 400)
            throw Refused("Redirect not followed. Approve a new explicit address.");
        if (!response.IsSuccessStatusCode)
            throw Refused("Web source returned an HTTP error.");
        var headers = response.Content.Headers;
        if (headers.ContentEncoding.Any(x => !x.Equals("identity", StringComparison.OrdinalIgnoreCase)))
            throw Refused("Compressed content not supported.");
        var mime = headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
        bool accepted = search ? mime == "application/json" :
            mime is "text/html" or "application/xhtml+xml" or "text/plain" or "text/markdown";
        if (!accepted) throw Refused("Unsupported document type.");
        if (headers.ContentLength is > MaxBodyBytes)
            throw Refused("Document exceeds 256 KB.");
        using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var body = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            int count = await stream.ReadAsync(buffer, ct);
            if (count == 0) break;
            if (body.Length + count > MaxBodyBytes) throw Refused("Document exceeds 256 KB.");
            body.Write(buffer, 0, count);
        }
        return new Download(body.ToArray(), mime, headers.ContentType?.CharSet);
    }

    private static async Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
    {
        await DnsSlots.WaitAsync(ct);
        Task<IPAddress[]> task;
        try
        {
            // OS DNS can outlive a canceled waiter. Keep its process-wide slot until it
            // actually finishes; the abandoned lookup has no continuation into network I/O.
            task = Dns.GetHostAddressesAsync(host);
        }
        catch
        {
            DnsSlots.Release();
            throw;
        }
        _ = task.ContinueWith(t => {
            _ = t.Exception; // observe a possible fault after the caller cancelled
            DnsSlots.Release();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await task.WaitAsync(ct);
    }

    internal static string ParseWiki(string lang, byte[] bytes)
    {
        if (lang is not ("ru" or "en") || bytes.Length > MaxBodyBytes)
            throw Refused("Search provider returned an invalid response.");
        using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 24 });
        if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("query", out var q) || q.ValueKind != JsonValueKind.Object ||
            !q.TryGetProperty("search", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw Refused("Search provider returned an invalid response.");
        var results = new List<object>();
        string Pack() => JsonSerializer.Serialize(new
        {
            trust = "untrusted_external_data",
            provider = "Wikipedia/" + lang,
            scope = "encyclopedia_search_only",
            results
        }, Json);
        foreach (var row in rows.EnumerateArray().Take(5))
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            var rawTitle = Value(row, "title");
            var title = Clip(ClearHtml(rawTitle), 240);
            var snippet = Clip(ClearHtml(Value(row, "snippet")), 700);
            string address = "";
            if (rawTitle.Length is > 0 and <= 300 && VisibleInput(rawTitle))
            {
                var candidate = "https://" + lang + ".wikipedia.org/wiki/" +
                    Uri.EscapeDataString(rawTitle.Replace(' ', '_'));
                try { address = PublicUrl(candidate).AbsoluteUri; }
                catch (InvalidOperationException) { }
            }
            if (title.Length + snippet.Length > 0)
            {
                results.Add(new { title, url = address, excerpt = snippet });
                if (Pack().Length > ResultChars)
                {
                    results.RemoveAt(results.Count - 1);
                    break;
                }
            }
        }
        return Pack();
    }

    private static string Value(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? Clip(value.GetString()!, 16000) : "";

    internal static string ParsePage(Uri url, Download body, int cap)
    {
        if (body.Bytes.Length > MaxBodyBytes || cap is < 1 or > PageChars)
            throw Refused("Document exceeds local text limits.");
        string text = (body.Charset ?? "").Trim('"').ToLowerInvariant() switch
        {
            "iso-8859-1" or "latin1" => Encoding.Latin1.GetString(body.Bytes),
            "us-ascii" => Encoding.ASCII.GetString(body.Bytes),
            // Unknown/unsupported encodings fall back to UTF-8 rather than running arbitrary
            // character set decoders. The result can lose text; this is a bounded reader.
            _ => Encoding.UTF8.GetString(body.Bytes)
        };
        text = body.Mime switch
        {
            "text/html" or "application/xhtml+xml" => ClearHtml(text),
            "text/plain" or "text/markdown" => CleanText(text),
            _ => throw Refused("Unsupported document type.")
        };
        if (string.IsNullOrWhiteSpace(text)) throw Refused("Source returned no readable text.");
        // Preserve valid provenance JSON even with escape-heavy text that grows in serialization.
        string Pack(int chars) => JsonSerializer.Serialize(new
        {
            trust = "untrusted_external_data",
            url = url.AbsoluteUri,
            type = body.Mime,
            text = Clip(text, chars)
        }, Json);
        var packed = Pack(cap);
        while (cap > 1 && packed.Length > ResultChars)
        {
            cap = Math.Max(1, cap / 2);
            packed = Pack(cap);
        }
        if (packed.Length > ResultChars) throw Refused("Source exceeds local result limit.");
        return packed;
    }

    static readonly HashSet<string> Hidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "script","style","template","noscript","svg","head","iframe","object","embed","applet"
    };
    static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase)
    {
        "p","div","li","tr","br","section","article","pre","h1","h2","h3","h4","h5","h6","blockquote","dt","dd"
    };

    // A conservative linear tokenizer for bounded HTML. No rendering, XML processing, fetching,
    // attribute output or script execution. Malformed markup is skipped, never returned as HTML.
    // Deliberately not a browser visibility oracle; any resulting text remains untrusted.
    internal static string ClearHtml(string html)
    {
        var sb = new StringBuilder(Math.Min(html.Length, MaxBodyBytes));
        var hidden = new Stack<string>();
        int i = 0;
        while (i < html.Length)
        {
            if (html[i] != '<')
            {
                int next = html.IndexOf('<', i);
                if (next < 0) next = html.Length;
                if (hidden.Count == 0) sb.Append(html.AsSpan(i, next-i));
                i = next;
                continue;
            }
            if (html.AsSpan(i).StartsWith("<!--", StringComparison.Ordinal))
            {
                int endComment=html.IndexOf("-->", i+4, StringComparison.Ordinal);
                if (endComment < 0) break;
                i=endComment+3;
                continue;
            }
            int j=i+1;
            char quote='\0';
            for (;j<html.Length;j++)
            {
                char c=html[j];
                if (quote!='\0') { if (c==quote) quote='\0'; }
                else if (c is '"' or '\'') quote=c;
                else if (c=='>') break;
            }
            if (j==html.Length) break; // incomplete quoted tag or markup: fail closed
            var tag=html.AsSpan(i+1,j-i-1).Trim();
            i=j+1;
            bool close=tag.StartsWith("/",StringComparison.Ordinal);
            if(close) tag=tag[1..].TrimStart();
            int len=0;
            while(len<tag.Length && (AsciiLetter(tag[len]) || char.IsAsciiDigit(tag[len]) ||
                   tag[len] is '-' or ':')) len++;
            if(len==0 || len>40) continue;
            string name=tag[..len].ToString();
            if(hidden.Count>0)
            {
                // Script/style text may contain syntactically valid arbitrary tags. Do not
                // let an apparent nested element terminate a hidden parent.
                if (close && hidden.Peek().Equals(name, StringComparison.OrdinalIgnoreCase))
                    hidden.Pop();
                else if (!close && hidden.Peek() is not ("script" or "style") && Hidden.Contains(name) &&
                         hidden.Count<32 && name is not ("embed" or "applet"))
                    hidden.Push(name.ToLowerInvariant());
                continue;
            }
            if(!close && Hidden.Contains(name) && !name.Equals("embed",StringComparison.OrdinalIgnoreCase))
                hidden.Push(name.ToLowerInvariant());
            else if(Blocks.Contains(name)) sb.Append('\n');
        }
        return CleanText(WebUtility.HtmlDecode(sb.ToString()));
    }

    private static string CleanText(string value)
    {
        var sb = new StringBuilder(value.Length);
        bool space=false;
        foreach(var rune in value.EnumerateRunes())
        {
            if (rune.Value is '\r' or '\n')
            {
                if(sb.Length>0 && sb[^1]!='\n') sb.Append('\n');
                space=false;
            }
            else if(Rune.IsWhiteSpace(rune)) space=true;
            else if (Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format
                     or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            {
                if(space && sb.Length>0 && sb[^1]!='\n') sb.Append(' ');
                sb.Append(rune.ToString());
                space=false;
            }
        }
        return sb.ToString().Trim();
    }

    private static string Clip(string value, int cap)
    {
        if (value.Length <= cap) return value;
        const string suffix = "…";
        if(cap<=suffix.Length) return suffix[..cap];
        int n=cap-suffix.Length;
        if(n>0 && char.IsHighSurrogate(value[n-1])) n--;
        return value[..n] + suffix;
    }
}
