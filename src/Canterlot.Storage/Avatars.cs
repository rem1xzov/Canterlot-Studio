using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace Canterlot.Storage;

// Size-checked private assets; never extract to an archive-supplied path. Local files
// alone supply the portraits. Rendering/thumbnail decode belongs to the desktop UI.
public sealed partial class StudioStore
{
    const int MB=1024*1024, MaxImage=8*MB, MaxPack=48*MB;
    string AvatarDir=>Path.Combine(Root,"avatars");
    string AvatarIndex=>Path.Combine(AvatarDir,"index.json");
    Dictionary<string,string> Images()
    {
        if(!File.Exists(AvatarIndex))return [];
        var map=Disk.Json<Dictionary<string,string>>(AvatarIndex,4096);
        if(map.Count>11)throw new InvalidDataException("Invalid avatar list.");
        foreach(var (id,name) in map)
        {
            Catalog.Index(id);
            if(name is null||name.Length is not (68 or 69)||!name[..64].All(Uri.IsHexDigit)||name[64..] is not (".png" or ".jpg" or ".webp"))throw new InvalidDataException("Invalid avatar path.");
        }
        return map;
    }
    public string? AvatarPath(string id)
    {
        var i=Catalog.Index(id);
        if(Images().TryGetValue(id,out var name)){
            var local=Disk.LocalPath(Path.Combine(AvatarDir,name));return File.Exists(local)?local:null;
        }
        // Legacy imports were re-encoded as 96px PNG files; validate regardless.
        if(legacy is not null){
            var prior=Path.Combine(legacy,i.ToString(System.Globalization.CultureInfo.InvariantCulture)+".png");
            if(File.Exists(prior)){
                try{if(ImageFormat(Disk.Read(prior,MaxImage))==".png")return prior;}
                catch(Exception e) when(e is IOException or InvalidDataException or ArgumentException){}
            }
        }
        return null;
    }
    public void ImportAvatar(string id,string path){Catalog.Index(id);Install(new(){[id]=Disk.Read(path,MaxImage)});}
    public int ImportAvatarZip(string zipPath)
    {
        var raw=Disk.Read(zipPath,MaxPack);
        var count=ZipCount(raw);
        if(count==0)throw new InvalidDataException("Empty pack.");
        using var z=new ZipArchive(new MemoryStream(raw,false),ZipArchiveMode.Read,false);
        if(z.Entries.Count!=count)throw new InvalidDataException("Inconsistent archive.");
        var incoming=new Dictionary<string,byte[]>();
        long total=0;
        foreach(var e in z.Entries){
            var path=e.FullName;int fileKind=(e.ExternalAttributes>>16)&0xf000;
            if(path.Length>240 || path.Any(c=>c is '\\' or ':' or '\0' || char.IsControl(c)) ||
                (e.ExternalAttributes&(int)FileAttributes.ReparsePoint)!=0 || fileKind!=0&&fileKind!=0x8000&&fileKind!=0x4000 ||
                path.TrimEnd('/').Split('/').Any(s=>s.Length==0||s is "." or ".."||s.EndsWith('.')||s.EndsWith(' ')))throw new InvalidDataException("Invalid archive entry.");
            if(e.Length>MaxImage||(total=checked(total+e.Length))>MaxPack)throw new InvalidDataException("Pack is too large.");
            if(path.EndsWith('/')){if(e.Length!=0)throw new InvalidDataException("Invalid directory.");continue;}
            if(Path.GetExtension(path).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png" or ".webp"))continue;
            var slug=string.Concat(Path.GetFileNameWithoutExtension(path).Where(char.IsLetterOrDigit)).ToLowerInvariant();
            slug=slug.TrimStart("0123456789".ToCharArray());
            if(slug=="twilight")slug="twilightsparkle";
            if(slug is "cadence" or "princesscadence")slug="princesscadance";
            var prof=Catalog.Defaults.FirstOrDefault(p=>new[]{p.Id.Replace("-",""),p.Id.Replace("princess-","").Replace("-",""),string.Concat(p.Name.Where(char.IsLetterOrDigit)).ToLowerInvariant()}.Contains(slug));
            if(prof is null)continue;
            using var stream=e.Open();if(!incoming.TryAdd(prof.Id,Disk.Read(stream,e.Length,MaxImage)))throw new InvalidDataException("Duplicate portrait for one profile.");
        }
        if(incoming.Count==0)throw new InvalidDataException("Use character IDs as image filenames (e.g. rainbow-dash.png).");
        Install(incoming);return incoming.Count;
    }
    static int ZipCount(byte[] raw)
    {
        // Bound central directory before allocating ZipArchiveEntry objects, reject ZIP64 and split archives.
        for(int p=raw.Length-22;p>=Math.Max(0,raw.Length-65557);p--){
            if(BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(p))!=0x06054b50)continue;
            var end=raw.AsSpan(p);
            if(p+22+BinaryPrimitives.ReadUInt16LittleEndian(end[20..])!=raw.Length)continue;
            int n=BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
            uint size=BinaryPrimitives.ReadUInt32LittleEndian(end[12..]),off=BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
            if(BinaryPrimitives.ReadUInt32LittleEndian(end[4..])!=0||n!=BinaryPrimitives.ReadUInt16LittleEndian(end[8..])||n>64||size>65536||(long)off+size!=p)break;
            return n;
        }
        throw new InvalidDataException("Invalid or oversized ZIP directory.");
    }
    void Install(Dictionary<string,byte[]> assets){
        var prepared=assets.ToDictionary(k=>k.Key,k=>Convert.ToHexStringLower(SHA256.HashData(k.Value))+ImageFormat(k.Value));
        using var guard=Lock();var map=Images();
        var previous=map.Values.ToHashSet();var added=new HashSet<string>();
        try{
            foreach(var (id,data) in assets){
                var name=prepared[id];var path=Path.Combine(AvatarDir,name);
                if(!File.Exists(path)){Disk.Write(path,data,MaxImage);added.Add(name);}
                map[id]=name;
            }
            Disk.WriteJson(AvatarIndex,map,4096);
        }catch{
            Clean(added.Except(previous));throw;
        }
        Clean(previous.Except(map.Values));
    }
    void Clean(IEnumerable<string> names){foreach(var n in names)try{File.Delete(Disk.LocalPath(Path.Combine(AvatarDir,n)));}catch(IOException){}catch(UnauthorizedAccessException){}}
    static string ImageFormat(ReadOnlySpan<byte> b)
    {
        static void Check(long w,long h){if(w<1||h<1||w>8192||h>8192||w*h>16000000)throw new InvalidDataException("Portrait dimensions exceed limits.");}
        if(b.Length>=45 && b[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) && b.Slice(12,4).SequenceEqual("IHDR"u8))
        {
            Check(BinaryPrimitives.ReadUInt32BigEndian(b[16..]),BinaryPrimitives.ReadUInt32BigEndian(b[20..]));
            bool idat=false;
            for(int p=8;p<=b.Length-12;){
                uint n=BinaryPrimitives.ReadUInt32BigEndian(b[p..]);if(n>b.Length-p-12)break;
                var kind=b.Slice(p+4,4);
                if(kind.SequenceEqual("acTL"u8))break;
                if(kind.SequenceEqual("IDAT"u8))idat=true;
                p+=12+(int)n;
                if(kind.SequenceEqual("IEND"u8)){if(idat&&n==0&&p==b.Length)return ".png";break;}
            }
        }
        else if(b.Length>=12 && b[0]==255 && b[1]==216 && b[^2]==255 && b[^1]==217){
            for(int i=2;i<b.Length-3 && b[i++]==255;){
                while(i<b.Length&&b[i]==255)i++;if(i>=b.Length)break;
                byte marker=b[i++];if(marker is 0xd9 or 0xda||i>b.Length-2)break;
                int n=BinaryPrimitives.ReadUInt16BigEndian(b[i..]);if(n<2||n>b.Length-i)break;
                if(marker is 0xc0 or 0xc1 or 0xc2){if(n<8)break;Check(BinaryPrimitives.ReadUInt16BigEndian(b[(i+5)..]),BinaryPrimitives.ReadUInt16BigEndian(b[(i+3)..]));return ".jpg";}
                i+=n;
            }
        }
        else if(b.Length>=30 && b[..4].SequenceEqual("RIFF"u8) && b.Slice(8,4).SequenceEqual("WEBP"u8) && BinaryPrimitives.ReadUInt32LittleEndian(b[4..])==b.Length-8){
            for(int i=12;i<=b.Length-8;){
                var kind=b.Slice(i,4);uint n=BinaryPrimitives.ReadUInt32LittleEndian(b[(i+4)..]);
                if(n>b.Length-i-8)break;var d=b.Slice(i+8,(int)n);
                if(kind.SequenceEqual("ANIM"u8)||kind.SequenceEqual("ANMF"u8))break;
                if(kind.SequenceEqual("VP8X"u8)){if(n!=10||(d[0]&2)!=0)break;Check(1+d[4]+(d[5]<<8)+(d[6]<<16),1+d[7]+(d[8]<<8)+(d[9]<<16));}
                if(kind.SequenceEqual("VP8 "u8)&&n>=10&&d.Slice(3,3).SequenceEqual(new byte[]{157,1,42})){
                    Check(BinaryPrimitives.ReadUInt16LittleEndian(d[6..])&0x3fff,BinaryPrimitives.ReadUInt16LittleEndian(d[8..])&0x3fff);return ".webp";
                }
                if(kind.SequenceEqual("VP8L"u8)&&n>=5&&d[0]==47){uint bits=BinaryPrimitives.ReadUInt32LittleEndian(d[1..]);Check(1+(bits&16383),1+((bits>>14)&16383));return ".webp";}
                i+=8+(int)n+(int)(n&1);
            }
        }
        throw new InvalidDataException("Expected a single PNG, JPEG or WebP portrait.");
    }
}
