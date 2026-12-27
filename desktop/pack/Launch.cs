using System;
using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Forms;
[assembly:AssemblyTitle("Canterlot Studio")]
[assembly:AssemblyProduct("Canterlot Studio")]
[assembly:AssemblyVersion("0.4.0.0")]
class Launch {
 [STAThread] static void Main(){
  try {
   var asm=Assembly.GetExecutingAssembly();
   var cache=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Canterlot Studio","Portable");
   Directory.CreateDirectory(cache);
   var app=Path.Combine(cache,asm.ManifestModule.ModuleVersionId.ToString("N"));
   if(!Directory.Exists(app)){
    var tmp=Path.Combine(cache,Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(tmp);
    using(var zip=new ZipArchive(asm.GetManifestResourceStream("payload"),ZipArchiveMode.Read)){
     zip.ExtractToDirectory(tmp);
    }
    try{Directory.Move(tmp,app);}catch(IOException){if(!Directory.Exists(app))throw;}
   }
   var proc=new ProcessStartInfo(Path.Combine(app,"Canterlot.Studio.exe")){UseShellExecute=false,WorkingDirectory=app};
   proc.EnvironmentVariables["DOTNET_ROOT_X64"]=proc.EnvironmentVariables["DOTNET_ROOT"]=Path.Combine(app,"runtime");
   Process.Start(proc);
  }catch(Exception e){MessageBox.Show(e.Message,"Canterlot Studio");}
 }
}
