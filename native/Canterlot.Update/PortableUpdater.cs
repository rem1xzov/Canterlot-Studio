using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Canterlot.Update;

// The portable distribution consists of ONE downloaded .exe. The running UI lives in a
// different, immutable per-build cache. Never update that cache or the user's Studio profile.
internal sealed class PortableUpdater(HttpClient http, string launcher, string current, Guid cacheId, string? originalDigest=null)
{
    const string ReadyVar = "CANTERLOT_PORTABLE_READY", FailedVar = "CANTERLOT_PORTABLE_FAILED";
    internal Task<UpdateOffer?> Check(CancellationToken ct) => new ReleaseFeed(http).Latest(current,ct,portable:true);
    internal static PortableUpdater Create(HttpClient http,string version,PortableLauncherPath context,PortableLauncherPath.Candidate selected)
    {
        return new(http,selected.Path,version,context.CacheId,selected.Digest);
    }
    internal static void SignalReady() => Signal(ReadyVar);
    static void Signal(string variable)
    {
        string? value=Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable,null);
        if(!OperatingSystem.IsWindows()||!Guid.TryParseExact(value,"N",out var id))return;
        try{using var handle=EventWaitHandle.OpenExisting(@"Local\Canterlot-"+id.ToString("N"));handle.Set();}
        catch(WaitHandleCannotBeOpenedException){} catch(UnauthorizedAccessException){}
    }
    static void CheckIdentity(PortableLauncherPath.Candidate launcher,Version expected,Guid id,string digest)
    {
        if(launcher.Version!=expected || launcher.Id!=id || !PortableLauncherPath.SameDigest(launcher.Digest,digest))
            throw new InvalidDataException("Исходный EXE уже изменён. Обновление отменено; файл не заменён.");
    }
    internal async Task Install(UpdateOffer offer,CancellationToken ct,TimeSpan? fixtureTimeout=null)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        var from=ReleaseFeed.Parse(current); var to=ReleaseFeed.Parse(offer.Version);
        if(to<=from || !Path.IsPathFullyQualified(launcher) || !launcher.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Обновление устарело или файл запуска недоступен.");
        var path=Path.GetFullPath(launcher);var dir=Path.GetDirectoryName(path)!;
        if(path.StartsWith(@"\\",StringComparison.Ordinal)||path.IndexOf(':',2)>=0||new DriveInfo(Path.GetPathRoot(path)!).DriveType==DriveType.Network)
            throw new IOException("Автообновление поддерживает только обычный локальный EXE.");
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        using var gate=new Semaphore(1,1,@"Local\Canterlot-Update-"+key);
        if(!gate.WaitOne(0))throw new InvalidOperationException("Другое окно уже обновляет приложение.");
        string? scratch=null,stage=null,backup=null;
        var stem=Path.Combine(dir,".canterlot-update-"+Guid.NewGuid().ToString("N"));

        bool replaced=false;bool ready=false;string? beforeDigest=null;
        try{
            var before=PortableLauncherPath.Inspect(path);
            var digest=originalDigest??before.Digest;beforeDigest=digest;
            CheckIdentity(before,from,cacheId,digest);
            // File.Replace requires the same volume. Keep transient files out of Downloads.
            var cache=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Canterlot Studio","Updates");
            if(string.Equals(Path.GetPathRoot(cache),Path.GetPathRoot(dir),StringComparison.OrdinalIgnoreCase)){
                Directory.CreateDirectory(cache);
                PackageTree.NoLinks(cache);
                stem=Path.Combine(cache,Path.GetFileName(stem));
            }else{
                Directory.CreateDirectory(stem);
                PackageTree.NoLinks(stem);
                File.SetAttributes(stem,File.GetAttributes(stem)|FileAttributes.Hidden);
                scratch=stem;
                stem=Path.Combine(scratch,"update");
            }
            stage=stem+".download";backup=stem+".previous.exe";
            await new ReleaseFeed(http).Download(offer,stage,ct);
            var next=PortableLauncherPath.Inspect(stage,exe:false);
            var nextId=next.Id;
            if(nextId==cacheId||next.Version!=to||!PortableLauncherPath.SameDigest(next.Digest,offer.Digest))throw new InvalidDataException("Неожиданная сборка обновления.");
            CheckIdentity(PortableLauncherPath.Inspect(path),from,cacheId,digest);
            ct.ThrowIfCancellationRequested();
            string readyId=Guid.NewGuid().ToString("N"),failedId=Guid.NewGuid().ToString("N");
            using var signal=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\Canterlot-"+readyId);
            using var failed=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\Canterlot-"+failedId);
            PackageTree.NoLinks(dir);PackageTree.NoLinks(stage);PackageTree.NoLinks(path);
            File.Replace(stage,path,backup);replaced=true;
            try{
                CheckIdentity(PortableLauncherPath.Inspect(backup),from,cacheId,digest);
                var start=new ProcessStartInfo(path){UseShellExecute=false,WorkingDirectory=dir};
                start.Environment[ReadyVar]=readyId;start.Environment[FailedVar]=failedId;
                Process started;
                // Validate the final path again, and keep it open without write/delete sharing
                // until CreateProcess has mapped the exact bytes into the child.
                PackageTree.NoLinks(path);
                using(var verified=PortableLauncherPath.OpenLocal(path,true)){
                    if(!CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(verified,ct),Convert.FromHexString(offer.Digest)))
                        throw new InvalidDataException("Скачанный файл изменён до запуска.");
                    started=Process.Start(start)??throw new IOException("Новая версия не запустилась.");
                }
                using var process=started;
                await process.WaitForExitAsync(ct); // launcher exits after handing off to the UI; avoid racing its executable lock
                var result=await Task.Run(()=>WaitHandle.WaitAny([signal,failed],fixtureTimeout??TimeSpan.FromMinutes(6)));
                if(result!=0){if(!process.HasExited)await Task.Run(()=>process.WaitForExit(5000));throw new IOException("Новая версия не подтвердила запуск.");}
                ready=true;
            }catch(Exception e){
                // Restore only if this exact transaction still owns both files (a user may move either).
                try{
                    CheckIdentity(PortableLauncherPath.Inspect(path),to,nextId,offer.Digest);
                    CheckIdentity(PortableLauncherPath.Inspect(backup),from,cacheId,digest);
                    File.Replace(backup,path,null);
                }catch(Exception rollback){throw new IOException($"Не удалось вернуть предыдущий EXE. Он сохранён здесь: {backup}",new AggregateException(e,rollback));}
                throw new IOException("Новая версия не открылась. Предыдущий EXE восстановлен.",e);
            }
        }finally{
            // Content, chats and credentials are never touched. Keep the backup on any uncertain outcome.
            if(!replaced && stage!=null)TryDelete(stage);
            if(ready && File.Exists(backup)){
                // Do not delete an unexpectedly changed backup after launch.
                try{CheckIdentity(PortableLauncherPath.Inspect(backup),from,cacheId,originalDigest??beforeDigest!);TryDelete(backup);}
                catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or BadImageFormatException){}
            }
            if(scratch!=null)try{Directory.Delete(scratch,false);}catch(IOException){}catch(UnauthorizedAccessException){}
            gate.Release();
        }
    }
    static void TryDelete(string file){try{if(File.Exists(file)){PackageTree.NoLinks(file);File.Delete(file);}}catch(IOException){}catch(UnauthorizedAccessException){}}
}
