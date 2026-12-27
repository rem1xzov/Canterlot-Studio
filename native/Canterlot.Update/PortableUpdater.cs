using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

namespace Canterlot.Update;

// The portable distribution consists of ONE downloaded .exe. The running UI lives in a
// different, immutable per-build cache. Never update that cache or the user's Studio profile.
internal sealed class PortableUpdater(HttpClient http, string launcher, string current, Guid cacheId)
{
    const string ReadyVar = "CANTERLOT_PORTABLE_READY", FailedVar = "CANTERLOT_PORTABLE_FAILED";
    internal Task<UpdateOffer?> Check(CancellationToken ct) => new ReleaseFeed(http).Latest(current,ct,portable:true);
    internal static PortableUpdater Create(HttpClient http,string version)
    {
        var root=Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var cache=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Canterlot Studio","Portable");
        var path=Environment.GetEnvironmentVariable("CANTERLOT_LAUNCHER");
        if(!OperatingSystem.IsWindows() || String.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) ||
            !string.Equals(Path.GetDirectoryName(root),cache,StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Environment.ProcessPath,Path.Combine(root,"Canterlot.Studio.exe"),StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(Path.GetFileName(root),"N",out var id))
            throw new InvalidOperationException("Для установки запустите скачанный Canterlot-Studio.exe.");
        return new PortableUpdater(http,path,version,id);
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
    static Guid Identity(string path,Version version)
    {
        PackageTree.NoLinks(path);
        using var stream=File.OpenRead(path);
        using var pe=new PEReader(stream);
        if(!pe.HasMetadata)throw new InvalidDataException("Файл не является переносной сборкой Canterlot Studio.");
        var meta=pe.GetMetadataReader();
        if(!meta.IsAssembly || meta.GetAssemblyDefinition().Version!=new Version(version.Major,version.Minor,version.Build,0) ||
           FileVersionInfo.GetVersionInfo(path).ProductName!="Canterlot Studio")
            throw new InvalidDataException("Версия или тип файла не совпадает. Исходный EXE не заменён.");
        return meta.GetGuid(meta.GetModuleDefinition().Mvid);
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
        var stem=Path.Combine(dir,".canterlot-update-"+Guid.NewGuid().ToString("N"));
        var stage=stem+".download";var backup=stem+".previous.exe";
        bool replaced=false;bool ready=false;
        try{
            if(Identity(path,from)!=cacheId)throw new InvalidDataException("Исходный EXE уже изменён. Откройте актуальную копию вручную.");
            await new ReleaseFeed(http).Download(offer,stage,ct);
            var nextId=Identity(stage,to);if(nextId==cacheId)throw new InvalidDataException("Неожиданная сборка обновления.");
            if(Identity(path,from)!=cacheId)throw new InvalidDataException("Файл запуска изменён. Обновление отменено.");
            ct.ThrowIfCancellationRequested();
            string readyId=Guid.NewGuid().ToString("N"),failedId=Guid.NewGuid().ToString("N");
            using var signal=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\Canterlot-"+readyId);
            using var failed=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\Canterlot-"+failedId);
            PackageTree.NoLinks(dir);PackageTree.NoLinks(stage);PackageTree.NoLinks(path);
            File.Replace(stage,path,backup);replaced=true;
            try{
                var start=new ProcessStartInfo(path){UseShellExecute=false,WorkingDirectory=dir};
                start.Environment[ReadyVar]=readyId;start.Environment[FailedVar]=failedId;
                Process started;
                // Validate the final path again, and keep it open without write/delete sharing
                // until CreateProcess has mapped the exact bytes into the child.
                PackageTree.NoLinks(path);
                using(var verified=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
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
                    if(Identity(path,to)!=nextId || Identity(backup,from)!=cacheId)throw new IOException();
                    File.Replace(backup,path,null);
                }catch(Exception rollback){throw new IOException($"Не удалось вернуть предыдущий EXE. Он сохранён здесь: {backup}",new AggregateException(e,rollback));}
                throw new IOException("Новая версия не открылась. Предыдущий EXE восстановлен.",e);
            }
        }finally{
            // Content, chats and credentials are never touched. Keep the backup on any uncertain outcome.
            if(!replaced)TryDelete(stage);
            if(ready)TryDelete(backup);
            gate.Release();
        }
    }
    static void TryDelete(string file){try{if(File.Exists(file)){PackageTree.NoLinks(file);File.Delete(file);}}catch(IOException){}catch(UnauthorizedAccessException){}}
}
