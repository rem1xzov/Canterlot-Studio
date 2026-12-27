using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Canterlot.Update;

public sealed class UpdateOffer
{
    internal UpdateOffer(string version, Uri address, string digest, long bytes) =>
        (Version, Address, Digest, Bytes) = (version, address, digest, bytes);
    public string Version { get; }
    public long Bytes { get; }
    internal Uri Address { get; }
    internal string Digest { get; }
}

// The GitHub release feed is the trust anchor. No credentials or system shell involved.
internal sealed class ReleaseFeed(HttpClient http)
{
    internal const long MaxDownload = 300L * 1024 * 1024;
    internal const string Api = "https://api.github.com/repos/rem1xzov/Canterlot-Studio/releases/latest";
    internal static Version Parse(string value) =>
        value.Length <= 32 && Regex.IsMatch(value, @"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z", RegexOptions.CultureInvariant)
        && Version.TryParse(value, out var version) ? version : throw new InvalidDataException("Expected a stable version: X.Y.Z.");

    internal async Task<UpdateOffer?> Latest(string current, CancellationToken ct, bool portable = false)
    {
        var installed = Parse(current);
        using var request = new HttpRequestMessage(HttpMethod.Get, Api);
        request.Headers.UserAgent.ParseAdd("CanterlotStudio-Updater/1");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var memory = new MemoryStream();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        await CopyLimited(stream, memory, 2 * 1024 * 1024, ct);
        using var doc = JsonDocument.Parse(memory.ToArray());
        var root = doc.RootElement;
        string? tag = root.GetProperty("tag_name").GetString();
        if (root.GetProperty("prerelease").GetBoolean() || root.GetProperty("draft").GetBoolean()) return null;
        if (tag is null || !tag.StartsWith('v') || Parse(tag[1..]) <= installed) return null;
        var ver = tag[1..]; var name = portable ? "Canterlot-Studio.exe" : $"Canterlot-Studio-{ver}-win-x64.zip";
        var address = $"https://github.com/rem1xzov/Canterlot-Studio/releases/download/{tag}/{name}";
        var files = root.GetProperty("assets").EnumerateArray().Where(a => a.GetProperty("name").GetString()==name).ToList();
        if (files.Count != 1) throw new InvalidDataException("Release has no unique compatible Windows package.");
        var file = files[0];
        var digest = file.TryGetProperty("digest",out var d) ? d.GetString() : null;
        var size = file.GetProperty("size").GetInt64();
        if (file.GetProperty("browser_download_url").GetString()!=address || size is <=0 or >MaxDownload ||
            digest is null || !Regex.IsMatch(digest, @"\Asha256:[0-9A-Fa-f]{64}\z"))
            throw new InvalidDataException("Untrusted package URL, size or GitHub SHA-256 digest.");
        return new UpdateOffer(ver, new Uri(address), digest[7..], size);
    }

    internal async Task Download(UpdateOffer offer, string path, CancellationToken ct)
    {
        Uri address = offer.Address;
        for (int hop = 0; hop <= 3; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd("CanterlotStudio-Updater/1");
            using var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                var next = response.Headers.Location;
                if (next is not { IsAbsoluteUri:true, Scheme:"https", IsDefaultPort:true, UserInfo:"", Fragment:"" } ||
                    next.IdnHost is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new InvalidDataException("Refused package redirect outside GitHub release storage.");
                address=next; continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long l && l != offer.Bytes)
                throw new InvalidDataException("Download length differs from GitHub metadata.");
            await using var from = await response.Content.ReadAsStreamAsync(ct);
            await using var to = new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,81920,true);
            if (await CopyLimited(from,to,offer.Bytes,ct)!=offer.Bytes) throw new InvalidDataException("Incomplete download.");
            to.Position=0;
            if (!CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(to,ct),Convert.FromHexString(offer.Digest)))
                throw new InvalidDataException("Download checksum does not match GitHub.");
            return;
        }
        throw new InvalidDataException("Too many download redirects.");
    }

    internal static async Task<long> CopyLimited(Stream from, Stream to, long limit, CancellationToken ct)
    {
        var buf = new byte[81920]; long total=0; int n;
        while ((n=await from.ReadAsync(buf,ct))>0)
        {
            total+=n;
            if (total>limit) throw new InvalidDataException("Size limit exceeded.");
            await to.WriteAsync(buf.AsMemory(0,n),ct);
        }
        return total;
    }
}
