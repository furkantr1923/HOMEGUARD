; HomeGuard setup - Inno Setup 6.6 or newer
#define AppName "HomeGuard"
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\app"
#endif

[Setup]
AppId={{3F6B2C71-94AD-4E0B-8C1D-7A52E0D4B916}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Furkan Baykal
AppCopyright=© 2026 Furkan Baykal
AppPublisherURL=https://github.com/furkantr1923
VersionInfoVersion={#AppVersion}.0
VersionInfoDescription=HomeGuard Kurulumu
DefaultDirName={autopf}\HomeGuard
DefaultGroupName=HomeGuard
DisableProgramGroupPage=yes
DisableDirPage=no
DisableWelcomePage=no
LicenseFile=KULLANIM-KOSULLARI.txt
; Installs per user without administrator rights; "for all users" can be chosen in the first dialog.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
AppMutex=HomeGuardRunning
CloseApplications=yes
OutputDir=..\artifacts
OutputBaseFilename=HomeGuard-Setup
SetupIconFile=..\src\HomeGuard.Desktop\Assets\homeguard.ico
UninstallDisplayIcon={app}\HomeGuard.exe
UninstallDisplayName={#AppName}
WizardStyle=modern dark
WizardImageFile=wizard.png
WizardSmallImageFile=wizard-small.png
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes

[Languages]
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\HomeGuard"; Filename: "{app}\HomeGuard.exe"; WorkingDir: "{app}"; Comment: "Akıllı ev, ağ ve cihaz güvenliği merkezi"
Name: "{autodesktop}\HomeGuard"; Filename: "{app}\HomeGuard.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\HomeGuard.exe"; Description: "{cm:LaunchProgram,HomeGuard}"; Flags: nowait postinstall skipifsilent

[Code]
// Everything the app needs ships with it (.NET, SQLite, LibVLC); the only real prerequisites are 64-bit Windows and free space.
function InitializeSetup(): Boolean;
var
  Free, Total: Cardinal;
begin
  Result := True;
  if GetSpaceOnDisk(ExpandConstant('{localappdata}'), True, Free, Total) and (Free < 600) then
    Result := SuppressibleMsgBox('HomeGuard için en az 600 MB boş alan önerilir. Yine de sürdürülsün mü?', mbConfirmation, MB_YESNO, IDYES) = IDYES;
end;

// Home data survives an uninstall unless the user explicitly asks for its removal.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
  Code: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    // Start-up entry and the scheduled tasks the app registered would otherwise point to a missing file.
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'HomeGuard');
    Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), '-NoProfile -Command "Get-ScheduledTask -TaskPath ''\HomeGuard\'' -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false"', '', SW_HIDE, ewWaitUntilTerminated, Code);
  end;
  if CurUninstallStep <> usPostUninstall then Exit;
  DataDir := ExpandConstant('{localappdata}\HomeGuard');
  if (not UninstallSilent) and DirExists(DataDir) then
    if MsgBox('HomeGuard kaldırıldı.' + #13#10#13#10 + 'Ev düzeniniz, cihaz kayıtlarınız, kamera kayıtlarınız ve yedekleriniz de silinsin mi?' + #13#10 + DataDir + #13#10#13#10 + 'Emin değilseniz Hayır seçin; yeniden kurduğunuzda kayıtlarınız yerinde olur.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(DataDir, True, True, True);
end;
