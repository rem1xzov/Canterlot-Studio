using System;
using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows.Forms;
[assembly:AssemblyTitle("Canterlot Studio")]
[assembly:AssemblyProduct("Canterlot Studio")]
[assembly:AssemblyVersion("0.5.3.0")]
[assembly:AssemblyFileVersion("0.5.3.0")]
class Launch {
 static bool Ready(string app){
  var runtime=Path.Combine(app,"runtime");
  return File.Exists(Path.Combine(app,"Canterlot.Studio.exe")) && File.Exists(Path.Combine(runtime,"dotnet.exe")) &&
   File.Exists(Path.Combine(runtime,"host","fxr",RuntimePins.Version,"hostfxr.dll")) &&
   File.Exists(Path.Combine(runtime,"shared","Microsoft.NETCore.App",RuntimePins.Version,"coreclr.dll")) &&
   File.Exists(Path.Combine(runtime,"shared","Microsoft.AspNetCore.App",RuntimePins.Version,"Microsoft.AspNetCore.dll")) &&
   File.Exists(Path.Combine(runtime,"shared","Microsoft.WindowsDesktop.App",RuntimePins.Version,"System.Windows.Forms.dll"));
 }
 static void NoLinks(string path){
  for(string p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))
   if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked cache paths are not supported.");
 }
 static void SignalFailure(){
  Guid id;if(!Guid.TryParseExact(Environment.GetEnvironmentVariable("CANTERLOT_PORTABLE_FAILED"),"N",out id))return;
  try{using(var h=System.Threading.EventWaitHandle.OpenExisting(@"Local\Canterlot-"+id.ToString("N")))h.Set();}
  catch(System.Threading.WaitHandleCannotBeOpenedException){} catch(UnauthorizedAccessException){}
 }
 static void Download(string url,string zipPath,string label,Label status){
  status.Text=label+": downloading from Microsoft…";Application.DoEvents();
  var request=(HttpWebRequest)WebRequest.Create(url);
  request.AllowAutoRedirect=false;request.Timeout=60000;request.ReadWriteTimeout=60000;
  using(var response=(HttpWebResponse)request.GetResponse()){
   if(response.StatusCode!=HttpStatusCode.OK)throw new IOException("Microsoft runtime download failed ("+response.StatusCode+").");
   using(var source=response.GetResponseStream()) using(var target=new FileStream(zipPath,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
    const long cap=160L*1024*1024;
    if(response.ContentLength>cap)throw new IOException("Unexpected runtime archive size.");
    byte[] buffer=new byte[128*1024];long total=0;int n;int last=-1;
    while((n=source.Read(buffer,0,buffer.Length))>0){
     total+=n;if(total>cap)throw new IOException("Unexpected runtime archive size.");target.Write(buffer,0,n);
     int mb=(int)(total/(1024*1024));if(mb!=last){last=mb;status.Text=label+": "+mb+" MB downloaded";Application.DoEvents();}
    }
   }
  }
 }
 // Cache hash-pinned official archives (outside version-specific app folders). On an
 // upgrade with unchanged runtime pins no download or second consent is necessary.
 static void InstallRuntime(string url,string hash,string store,string temp,string runtime,string label,Label status){
  NoLinks(store);string saved=Path.Combine(store,hash+".zip"),zipPath=saved;
  if(!File.Exists(saved)){zipPath=Path.Combine(temp,hash+".zip");Download(url,zipPath,label,status);}
  NoLinks(zipPath);
  status.Text=label+": verifying SHA-256…";Application.DoEvents();
  using(var stream=File.OpenRead(zipPath)){
  if(stream.Length>160L*1024*1024)throw new IOException("Unexpected runtime archive size.");
  string actual;using(var sha=SHA256.Create())actual=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();stream.Position=0;
  if(!String.Equals(actual,hash,StringComparison.Ordinal))throw new IOException("Microsoft runtime checksum mismatch; nothing installed.");
  // Only official, hash-pinned bytes are extracted. Preserve both archives' root notices even
  // when the second official ZIP replaces shared runtime files at the same patch version.
  status.Text=label+": unpacking…";Application.DoEvents();
  using(var archive=new ZipArchive(stream,ZipArchiveMode.Read,true)){
   foreach(var entry in archive.Entries){
    string dest=Path.GetFullPath(Path.Combine(runtime,entry.FullName));
    if(!dest.StartsWith(runtime+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("Unexpected archive path.");
    if(String.IsNullOrEmpty(entry.Name)){Directory.CreateDirectory(dest);continue;}
    Directory.CreateDirectory(Path.GetDirectoryName(dest));entry.ExtractToFile(dest,true);
    if(entry.FullName=="LICENSE.txt"||entry.FullName=="ThirdPartyNotices.txt"){
     string notices=Path.Combine(runtime,"licenses",label);Directory.CreateDirectory(notices);
     File.Copy(dest,Path.Combine(notices,entry.Name),true);
    }
   }
  }
  }
  if(zipPath!=saved){try{File.Move(zipPath,saved);}catch(IOException){if(!File.Exists(saved))throw;}}

 }
 [STAThread] static void Main(){
  string tmp=null;
  try {
   var asm=Assembly.GetExecutingAssembly();
   var cache=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Canterlot Studio","Portable");
   var store=Path.Combine(Path.GetDirectoryName(cache),"RuntimeArchives");
   var app=Path.Combine(cache,asm.ManifestModule.ModuleVersionId.ToString("N"));
   if(Directory.Exists(app))NoLinks(app);
   if(!Ready(app)){
    if(Directory.Exists(app))throw new IOException("Incomplete application cache. Run a fresh copy of the release after removing only its incomplete version folder: "+app);
    // Consent before contacting Microsoft, downloading anything or creating a local cache.
    bool needDownload=!File.Exists(Path.Combine(store,RuntimePins.WebSha256+".zip"))||!File.Exists(Path.Combine(store,RuntimePins.DesktopSha256+".zip"));
    if(needDownload && MessageBox.Show("The first launch needs the official Microsoft .NET "+RuntimePins.Version+" runtime (about 84 MB download). It will be downloaded directly from Microsoft, verified, and unpacked only for Canterlot Studio. No administrator rights or separate installation. Continue?\n\nПервый запуск: загрузить и проверить компоненты Microsoft .NET для этой программы?\n\nhttps://github.com/dotnet/core/blob/main/license-information-windows.md", "Canterlot Studio - First launch",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes){SignalFailure();return;}
    Directory.CreateDirectory(cache);NoLinks(cache);Directory.CreateDirectory(store);NoLinks(store);
    tmp=Path.Combine(cache,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(tmp);
    using(var zip=new ZipArchive(asm.GetManifestResourceStream("payload"),ZipArchiveMode.Read)) zip.ExtractToDirectory(tmp);
    var runtime=Path.Combine(tmp,"runtime");Directory.CreateDirectory(runtime);
    ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
    using(var progress=new Form{Text="Canterlot Studio — .NET",Width=470,Height=130,StartPosition=FormStartPosition.CenterScreen,FormBorderStyle=FormBorderStyle.FixedDialog,ControlBox=false})
    using(var status=new Label{Dock=DockStyle.Fill,TextAlign=System.Drawing.ContentAlignment.MiddleCenter}){
     progress.Controls.Add(status);progress.Show();Application.DoEvents();
     InstallRuntime(RuntimePins.WebUrl,RuntimePins.WebSha256,store,tmp,runtime,"ASP.NET",status);
     InstallRuntime(RuntimePins.DesktopUrl,RuntimePins.DesktopSha256,store,tmp,runtime,"Desktop",status);
     progress.Close();
    }
    if(!Ready(tmp))throw new IOException("Official runtime or application incomplete; nothing installed.");
    try{Directory.Move(tmp,app);}catch(IOException){if(!Ready(app))throw;}
   }
   // A pinned taskbar shortcut can start the cached UI directly without this environment.
   // Record the exact original outer launcher even when no cache extraction was needed.
   // Read-only cache / storage errors must not prevent using the already extracted app.
   try{LauncherRecord.Save(app,asm.Location,asm.ManifestModule.ModuleVersionId,asm.GetName().Version);}
   catch(IOException){}catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}
   var proc=new ProcessStartInfo(Path.Combine(app,"Canterlot.Studio.exe")){UseShellExecute=false,WorkingDirectory=app};
   proc.EnvironmentVariables["DOTNET_ROOT_X64"]=proc.EnvironmentVariables["DOTNET_ROOT"]=Path.Combine(app,"runtime");
   proc.EnvironmentVariables["CANTERLOT_LAUNCHER"]=asm.Location;
   Process.Start(proc);
  }catch(Exception e){SignalFailure();if(String.IsNullOrEmpty(Environment.GetEnvironmentVariable("CANTERLOT_PORTABLE_FAILED")))MessageBox.Show(e.Message,"Canterlot Studio");}
  finally{if(tmp!=null&&Directory.Exists(tmp)){try{Directory.Delete(tmp,true);}catch(IOException){}catch(UnauthorizedAccessException){}}}
 }
}
