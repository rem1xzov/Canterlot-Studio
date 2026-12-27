using Canterlot.Update;
using System.Diagnostics;
using System.Security.Cryptography;

sealed partial class DesktopUpdates
{
    const string Caption="Canterlot Studio — Обновление";

    // Dialogs belong to the native editor. JavaScript and model output cannot
    // manufacture a path or a confirmation. Re-validate even after user selection.
    PortableLauncherPath.Candidate? ChooseLauncher(IWin32Window owner,PortableLauncherPath local)
    {
        var origin=local.ReadOrigin();
        var inherited=local.TryValidate(Environment.GetEnvironmentVariable("CANTERLOT_LAUNCHER"),origin);
        var recorded=local.TryValidate(origin?.Path,origin);
        if(inherited!=null && recorded!=null && string.Equals(inherited.Path,recorded.Path,StringComparison.OrdinalIgnoreCase))
            return inherited;

        var known=inherited??recorded;
        if(known!=null){
            var confirm=MessageBox.Show(owner,
                "Обновление заменит этот проверенный переносной EXE:\n\n"+known.Path+"\n\nДа — обновить его. Нет — выбрать другую копию. Отмена — оставить всё как есть.",
                Caption,MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button3);
            if(confirm==DialogResult.Yes)return local.Validate(known.Path,origin??new(known.Path,current,known.Id,known.Digest));
            if(confirm!=DialogResult.No)return null;
        }else if(origin!=null && offered!=null && OfferAlreadyUpdated(owner,origin,offered)){
            // Old taskbar shortcuts start immutable, previous-version cache folders.
            // If that same outer EXE now contains the verified latest release,
            // do not touch it. Opening it explicitly gets the user out of the old UI.
            return null;
        }
        using var picker=new OpenFileDialog{
            Title="Выберите исходный переносной EXE Canterlot Studio "+current,
            Filter="Переносной EXE (*.exe)|*.exe",
            DefaultExt="exe",CheckFileExists=true,CheckPathExists=true,Multiselect=false,
            DereferenceLinks=false,InitialDirectory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads")
        };
        if(picker.ShowDialog(owner)!=DialogResult.OK)return null;
        return local.Validate(picker.FileName,origin);
    }

    bool redirected;
    bool OfferAlreadyUpdated(IWin32Window owner,PortableLauncherPath.Origin origin,UpdateOffer offer)
    {
        PortableLauncherPath.Candidate c;
        try{
            c=PortableLauncherPath.Inspect(origin.Path);
            if(c.Version!=ReleaseFeed.Parse(offer.Version)||c.Id==origin.Build||
               !PortableLauncherPath.SameDigest(c.Digest,offer.Digest))return false;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or BadImageFormatException){return false;}
        if(MessageBox.Show(owner,
            "Новая версия уже находится здесь:\n\n"+c.Path+"\n\nОткрыть её? Это окно закроется. Если старый ярлык закреплён на панели задач, открепите его и закрепите исходный EXE.",
            Caption,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return true;
        // Hold the checked bytes open until Windows has mapped precisely that EXE.
        // This is the exact hash already advertised by the trusted GitHub release feed.
        using(var stream=PortableLauncherPath.OpenLocal(c.Path,true)){
            PackageTree.NoLinks(c.Path);
            if(!PortableLauncherPath.SameDigest(Convert.ToHexString(SHA256.HashData(stream)),offer.Digest))
                throw new InvalidDataException("EXE изменился до запуска. Ничего не заменено.");
            using var child=Process.Start(new ProcessStartInfo(c.Path){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(c.Path)!});
            if(child==null)throw new IOException("Не удалось открыть уже обновлённый EXE.");
        }
        redirected=true;
        return true;
    }
}
