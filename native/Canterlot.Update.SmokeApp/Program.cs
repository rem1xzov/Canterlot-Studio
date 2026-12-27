// Offline fixture only. Never include it in a Studio release.
using System.Diagnostics;
using System.Text.Json;
using Canterlot.Update;

if (!OperatingSystem.IsWindows()) return 2;
string root=Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
string log=Path.Combine(Directory.GetParent(root)!.FullName,"activation.json");
if (args.Length==1 && args[0]=="--request-fixture-swap")
{
    var parent=Directory.GetParent(root)!.FullName;
    var work=Directory.GetDirectories(parent,".canterlot-update-*").Single();
    using var me=Process.GetCurrentProcess();
    var job=new{InstallName=Path.GetFileName(root),Previous="1.0.0",Next="2.0.0",Pid=me.Id,StartTicks=me.StartTime.ToUniversalTime().Ticks};
    File.WriteAllBytes(Path.Combine(work,"job.json"),JsonSerializer.SerializeToUtf8Bytes(job));
    var helper=PackageTree.StageHelper(root,work);
    using var started=Process.Start(new ProcessStartInfo(helper){WorkingDirectory=work,UseShellExecute=false,ArgumentList={"--apply"}});
    if (started==null) return 3;
    File.WriteAllText(Path.Combine(parent,"helper.pid"),started.Id.ToString());
    // Ensure the helper encounters a live, locked Studio process in the native test.
    Thread.Sleep(1500);
}
else
{
    var marker=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"canterlot.install.json")));
    File.WriteAllText(log,marker.RootElement.GetProperty("version").GetString());
    var tx=Environment.GetEnvironmentVariable("CANTERLOT_UPDATE_TX");
    StudioUpdater.SignalReady();
    if(Guid.TryParseExact(tx,"N",out _))
    {
        var disposable=Path.Combine(Directory.GetParent(root)!.FullName,".canterlot-update-"+tx);
        var cleanupDeadline=DateTime.UtcNow.AddSeconds(35);
        while(Directory.Exists(disposable)&&DateTime.UtcNow<cleanupDeadline)Thread.Sleep(100);
        if(Directory.Exists(disposable))return 4;
    }
}
return 0;
