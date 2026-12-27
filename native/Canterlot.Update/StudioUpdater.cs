using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text.Json;

namespace Canterlot.Update;

public sealed class StudioUpdater : IDisposable
{
    readonly HttpClient http = new(new HttpClientHandler
    {
        AllowAutoRedirect=false, UseCookies=false, UseDefaultCredentials=false, AutomaticDecompression=DecompressionMethods.None
    }) { Timeout=TimeSpan.FromMinutes(2) };
    readonly string root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    string Current => File.Exists(Path.Combine(root,PackageTree.Marker)) ? PackageTree.VersionOf(root) :
        (Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3)??"0.0.0");
    public async Task<UpdateOffer?> CheckAsync(CancellationToken cancellationToken=default)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        return await new ReleaseFeed(http).Latest(Current,limit.Token).ConfigureAwait(false);
    }

    /// <summary>Call ONLY after the user selects Install, then shut down the main window on success.</summary>
    public async Task InstallAsync(UpdateOffer offer,CancellationToken cancellationToken=default)
    {
        ArgumentNullException.ThrowIfNull(offer);
        if (!OperatingSystem.IsWindows() || !string.Equals(Environment.ProcessPath,Path.Combine(root,PackageTree.App),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Updating requires the installed Windows application.");
        var from=Current;
        if(ReleaseFeed.Parse(offer.Version)<=ReleaseFeed.Parse(from)) throw new InvalidOperationException("Update is not newer.");
        var parent=Directory.GetParent(root)?.FullName??throw new InvalidOperationException("Install folder cannot be a drive root.");
        PackageTree.Validate(root,from);
        var transaction=Path.Combine(parent,".canterlot-update-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(transaction);
        PackageTree.NoLinks(transaction);
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); timeout.CancelAfter(TimeSpan.FromMinutes(12));
            var zip=Path.Combine(transaction,"package.zip");
            var feed=new ReleaseFeed(http); await feed.Download(offer,zip,timeout.Token).ConfigureAwait(false);
            var stage=Path.Combine(transaction,"new");
            await PackageTree.Extract(zip,stage,timeout.Token).ConfigureAwait(false);
            PackageTree.Validate(stage,offer.Version);
            var exe=Path.Combine(transaction,PackageTree.Helper);
            File.Copy(Path.Combine(root,PackageTree.Helper),exe);
            using var current=Process.GetCurrentProcess();
            var job=new UpdateJob(Path.GetFileName(root),from,offer.Version,current.Id,current.StartTime.ToUniversalTime().Ticks);
            File.WriteAllBytes(Path.Combine(transaction,"job.json"),JsonSerializer.SerializeToUtf8Bytes(job));
            File.Delete(zip);
            timeout.Token.ThrowIfCancellationRequested();
            using var p=Process.Start(new ProcessStartInfo(exe) { UseShellExecute=false, WorkingDirectory=transaction, ArgumentList={"--apply"} })
                ??throw new IOException("Could not start the update helper.");
        }
        catch
        {
            // Only our newly created workspace. Never erase a live install or user configuration.
            try { Directory.Delete(transaction,true); } catch(IOException) {} catch(UnauthorizedAccessException) {}
            throw;
        }
    }

    public static void SignalReady()
    {
        if(!OperatingSystem.IsWindows()) return;
        var id=Environment.GetEnvironmentVariable("CANTERLOT_UPDATE_READY");
        Environment.SetEnvironmentVariable("CANTERLOT_UPDATE_READY",null);
        if(!Guid.TryParseExact(id,"N",out _)) return;
        try { using var e=EventWaitHandle.OpenExisting(@"Local\Canterlot-ready-"+id); e.Set(); ScheduleHelperCleanup(); }
        catch(WaitHandleCannotBeOpenedException) {}
    }
    // The old helper cannot unlink itself while executing on Windows. The new app cleans
    // only its own finished transaction, never backups or unrelated sibling folders.
    static void ScheduleHelperCleanup()
    {
        var tx=Environment.GetEnvironmentVariable("CANTERLOT_UPDATE_TX");
        var helperPid=Environment.GetEnvironmentVariable("CANTERLOT_UPDATE_PID");
        Environment.SetEnvironmentVariable("CANTERLOT_UPDATE_TX",null);
        Environment.SetEnvironmentVariable("CANTERLOT_UPDATE_PID",null);
        if(!Guid.TryParseExact(tx,"N",out _) || !int.TryParse(helperPid,out int pid) || pid<=0) return;
        var root=Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var parent=Directory.GetParent(root)?.FullName;
        if(parent==null)return;
        var work=Path.Combine(parent,".canterlot-update-"+tx);
        _=Task.Run(async()=>
        {
            try
            {
                try { using var p=Process.GetProcessById(pid); using var t=new CancellationTokenSource(TimeSpan.FromMinutes(2)); await p.WaitForExitAsync(t.Token); }
                catch(ArgumentException) { }
                PackageTree.NoLinks(work);
                var jobPath=Path.Combine(work,"job.json"); var exe=Path.Combine(work,PackageTree.Helper);
                if(Directory.GetFileSystemEntries(work).Length!=2 || !File.Exists(jobPath) || !File.Exists(exe)) return;
                PackageTree.NoLinks(jobPath); PackageTree.NoLinks(exe);
                if(new FileInfo(jobPath).Length>4096) return;
                var job=JsonSerializer.Deserialize<UpdateJob>(File.ReadAllBytes(jobPath));
                if(job is null||job.InstallName!=Path.GetFileName(root)||job.Next!=PackageTree.VersionOf(root))return;
                File.Delete(exe); File.Delete(jobPath); Directory.Delete(work,false);
            }
            catch(Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException or JsonException or InvalidDataException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
    }
    public void Dispose()=>http.Dispose();
}
internal record UpdateJob(string InstallName,string Previous,string Next,int Pid,long StartTicks);
