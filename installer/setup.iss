; The installer contains the tested IDE, its shortcut launcher and notices, not Microsoft's runtime archives.
; Compile with Inno Setup >= 6.7.1. Pins correspond to official release metadata (see lock and verification script).
#ifndef ProductVersion
  #error ProductVersion must be supplied
#endif
#ifndef PackageDir
  #error PackageDir must be supplied
#endif
#ifndef LauncherDir
  #error LauncherDir must be supplied
#endif
#ifndef ArtifactDir
  #error ArtifactDir must be supplied
#endif
#if PREPROCVER < EncodeVer(6,7,1)
  #error Inno Setup 6.7.1 or later required
#endif
#include "runtime-pins.iss"
[Setup]
AppId=CanterlotStudioPerUser
AppName=Canterlot Studio
AppVersion={#ProductVersion}
AppPublisher=Canterlot Studio
DefaultDirName={localappdata}\Programs\Canterlot Studio Desktop
DisableDirPage=yes
DisableProgramGroupPage=yes
UsePreviousAppDir=no
DisableReadyPage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.19045
OutputDir={#ArtifactDir}
OutputBaseFilename=Canterlot-Studio-{#ProductVersion}-Setup-win-x64
UninstallDisplayIcon={app}\app\Canterlot.Studio.exe
ArchiveExtraction=full
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
[Languages]
Name: en; MessagesFile: compiler:Default.isl
Name: ru; MessagesFile: compiler:Languages\Russian.isl
[Files]
Source: "{#WebUrl}"; DestDir: "{app}\runtime"; DestName: "aspnetcore-runtime.zip"; ExternalSize: {#WebExpanded}; Hash: "{#WebSha256}"; Flags: external download extractarchive ignoreversion recursesubdirs createallsubdirs; Check: NeedPrivate
Source: "{#DesktopUrl}"; DestDir: "{app}\runtime"; DestName: "windowsdesktop-runtime.zip"; ExternalSize: {#DesktopExpanded}; Hash: "{#DesktopSha256}"; Flags: external download extractarchive ignoreversion recursesubdirs createallsubdirs; Check: NeedPrivate
Source: "{#PackageDir}\*"; DestDir: "{app}\app"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#LauncherDir}\Launch.exe"; DestDir: "{app}"; Flags: ignoreversion
[Icons]
Name: "{userprograms}\Canterlot Studio"; Filename: "{app}\Launch.exe"; WorkingDir: "{app}"; IconFilename: "{app}\app\Canterlot.Studio.exe"
[Run]
Filename: "{app}\Launch.exe"; Description: "Canterlot Studio"; Flags: nowait postinstall skipifsilent
[CustomMessages]
en.PrivateNotice=Setup will download 84 MiB of official Microsoft .NET components, verify their checksums and install them privately for this IDE. Choose Install to continue. No separate program or administrator rights are needed. Microsoft terms: https://dotnet.microsoft.com/en-us/platform/free
ru.PrivateNotice=Установщик скачает 84 МиБ компонентов .NET с сайта Microsoft, проверит контрольные суммы и поместит их в папку этой IDE. Нажмите «Установить», чтобы продолжить. Отдельные программы и права администратора не нужны. Условия Microsoft: https://github.com/dotnet/core/blob/main/license-information-windows.md
en.GlobalNotice=Compatible Microsoft .NET components are already installed. No runtime download is needed.
ru.GlobalNotice=На компьютере уже есть нужные компоненты Microsoft .NET. Ничего дополнительно скачивать не нужно.
en.Occupied=The target directory is not empty. No files have been overwritten. For an existing installation use Check for updates in the app, or uninstall it before reinstalling.
ru.Occupied=Папка установки не пуста. Файлы не изменены. Для обновления используйте кнопку в приложении; для переустановки сначала удалите приложение.
[Code]
var PrivateNeeded: Boolean;
function HasFlag(const Value: String): Boolean;
var I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do if CompareText(ParamStr(I), Value) = 0 then begin Result := True; exit; end;
end;
function HasFramework(const Name, RequiredFile: String): Boolean;
var D: TFindRec; P, Patch: String; N: Integer;
begin
  Result := False;
  P := ExpandConstant('{commonpf64}\dotnet\shared\') + Name + '\';
  if FindFirst(P + '10.0.*', D) then try
    repeat
      Patch := Copy(D.Name, 6, Length(D.Name)); N := StrToIntDef(Patch, -1);
      if (N >= {#PatchFloor}) and (IntToStr(N) = Patch) and FileExists(P+D.Name+'\'+RequiredFile) then begin Result := True; exit; end;
    until not FindNext(D);
  finally FindClose(D); end;
end;
function InitializeSetup(): Boolean;
begin
  PrivateNeeded := HasFlag('/PRIVATEFRAMEWORK') or not (FileExists(ExpandConstant('{commonpf64}\dotnet\dotnet.exe')) and HasFramework('Microsoft.NETCore.App','coreclr.dll') and HasFramework('Microsoft.WindowsDesktop.App','PresentationFramework.dll') and HasFramework('Microsoft.AspNetCore.App','Microsoft.AspNetCore.dll'));
  Result := True;
end;
function NeedPrivate(): Boolean;
begin Result := PrivateNeeded; end;
function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := MemoDirInfo + NewLine + NewLine;
  if PrivateNeeded then Result := Result + CustomMessage('PrivateNotice') else Result := Result + CustomMessage('GlobalNotice');
end;
function PrepareToInstall(var NeedsRestart: Boolean): String;
var D: TFindRec; Dir: String;
begin
  Result := '';
  if WizardSilent and PrivateNeeded and not HasFlag('/ACQUIRE_RUNTIME') then begin Result := 'Silent download requires explicit /ACQUIRE_RUNTIME consent.'; exit; end;
  Dir := ExpandConstant('{app}');
  if CompareText(Dir,ExpandConstant('{localappdata}\Programs\Canterlot Studio Desktop')) <> 0 then begin Result := 'Custom destination is not supported.'; exit; end;
  if FindFirst(Dir+'\*', D) then try
    repeat if (D.Name <> '.') and (D.Name <> '..') then begin Result := CustomMessage('Occupied'); exit; end; until not FindNext(D);
  finally FindClose(D); end;
end;
