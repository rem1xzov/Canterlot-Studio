using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Canterlot.Update;

internal static class Program
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hwnd,string text,string caption,uint type);

    static int Main(string[] args)
    {
        if(!OperatingSystem.IsWindows()) return 2;
        try { Run(args).GetAwaiter().GetResult(); return 0; }
        catch(Exception ex)
        {
            MessageBoxW(IntPtr.Zero,"Update not completed. No settings were removed.\n"+ex.Message+
                "\nIf the Studio folder is missing, double-click this helper in its .canterlot-update folder to recover the previous version.","Canterlot Studio",0x10);
            return 1;
        }
    }

    static async Task Run(string[] args)
    {
        string work=Path.GetDirectoryName(Environment.ProcessPath!)!;
        string marker=Path.GetFileName(work);
        const string prefix=".canterlot-update-";
        if(!marker.StartsWith(prefix,StringComparison.Ordinal) || !Guid.TryParseExact(marker[prefix.Length..],"N",out _))
            throw new InvalidOperationException("Run the helper only from a staged update.");
        PackageTree.NoLinks(work);
        var jobFile=Path.Combine(work,"job.json");
        PackageTree.NoLinks(jobFile);
        if(new FileInfo(jobFile).Length>4096) throw new InvalidDataException("Invalid update job.");
        var job=JsonSerializer.Deserialize<UpdateJob>(File.ReadAllBytes(jobFile))??throw new InvalidDataException("Missing job.");
        if(PackageTree.Relative(job.InstallName).Contains('/') || ReleaseFeed.Parse(job.Previous)>=ReleaseFeed.Parse(job.Next))
            throw new InvalidDataException("Invalid update job.");
        var root=Path.Combine(Directory.GetParent(work)!.FullName,job.InstallName);
        if(args.Length==0 || args.SequenceEqual(new[]{"--recover"}))
        {
            var old=Path.Combine(work,"previous");
            if(Directory.Exists(root)) throw new IOException("The install folder is already present; no recovery performed.");
            PackageTree.Validate(old,job.Previous);
            Directory.Move(old,root);
            await LaunchOld(root);
            return;
        }
        if(!args.SequenceEqual(new[]{"--apply"})) throw new InvalidOperationException("Unknown command.");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        Process? parent=null;
        try { parent=Process.GetProcessById(job.Pid); } catch(ArgumentException) {}
        if(parent is not null)
        {
            using(parent)
            {
                if(parent.StartTime.ToUniversalTime().Ticks!=job.StartTicks ||
                    !string.Equals(parent.MainModule?.FileName,Path.Combine(root,PackageTree.App),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The update requester has changed.");
                await parent.WaitForExitAsync(limit.Token);
            }
        }
        await InstallTransaction.Swap(root,work,job.Previous,job.Next,Activate,LaunchOld);

        // Successful readiness handshake: discard the old, verified application files only.
        // On interruption the untouched previous tree is still available for manual recovery.
        try
        {
            var old=Path.Combine(work,"previous");
            PackageTree.Validate(old,job.Previous);
            Directory.Delete(old,true);
        }
        catch(IOException) {} catch(UnauthorizedAccessException) {}
    }

    static ProcessStartInfo StartInfo(string root)=>new(Path.Combine(root,PackageTree.App)) {WorkingDirectory=root,UseShellExecute=false};
    static Task LaunchOld(string root)
    {
        using var app=Process.Start(StartInfo(root))??throw new IOException("Could not restart previous version.");
        return Task.CompletedTask;
    }
    static async Task Activate(string root)
    {
        string nonce=Guid.NewGuid().ToString("N");
        using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\Canterlot-ready-"+nonce);
        var info=StartInfo(root);
        info.Environment["CANTERLOT_UPDATE_READY"]=nonce;
        info.Environment["CANTERLOT_UPDATE_PID"]=Environment.ProcessId.ToString();
        info.Environment["CANTERLOT_UPDATE_TX"]=Path.GetFileName(Path.GetDirectoryName(Environment.ProcessPath!)!)[".canterlot-update-".Length..];
        using var process=Process.Start(info)??throw new IOException("Could not start new version.");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(75));
        try
        {
            while(!ready.WaitOne(120))
            {
                if(process.HasExited) throw new IOException("Updated application exited before signaling ready.");
                await Task.Delay(60,timeout.Token);
            }
        }
        catch
        {
            if(!process.HasExited)
            {
                process.Kill(entireProcessTree:true);
                using var stopped=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await process.WaitForExitAsync(stopped.Token);
            }
            throw;
        }
    }
}
