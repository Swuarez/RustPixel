; RustPixel complete single-file Windows installer.
;
; release.ps1 builds the payload and passes MyAppVersion / PublishDir with /D.
; The defaults below keep a manual compile working too.
;
; Build the payload first:
;   dotnet publish RustPixel.csproj -c Release -r win-x64 --self-contained true ^
;     -p:PublishSingleFile=false -o publish\RustPixel-v0.6.0-win-x64
;
; Then compile:
;   "%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" installer\RustPixel.iss
;
; The resulting setup contains the self-contained .NET runtime, RustPixel,
; every managed/native dependency, and the WebView2 loader. No separate .NET
; runtime or DLLs are needed by the person installing it.

#define MyAppName "RustPixel"
#ifndef MyAppVersion
  #define MyAppVersion "0.6.0"
#endif
#define MyAppPublisher "Swuarez"
#define MyAppURL "https://github.com/Swuarez/RustPixel"
#define MyAppExeName "RustPixel.exe"
#define MyAppId "{{6E8B7A3F-6F42-4C8B-9D1A-3E7C5A9B2D14}"
#ifndef PublishDir
  #define PublishDir "..\publish\RustPixel-v0.6.0-win-x64"
#endif

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}/releases
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription={#MyAppName} Installer
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
VersionInfoVersion={#MyAppVersion}.0
DefaultDirName={localappdata}\Programs\RustPixel
DefaultGroupName={#MyAppName}
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=no
InfoBeforeFile=NOTICE.txt
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\releases
OutputBaseFilename=RustPixel-Setup-v{#MyAppVersion}
SetupIconFile=..\assets\brand\RustPixel.ico
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
UsePreviousAppDir=no
Uninstallable=no
SetupLogging=yes

[Files]
; Everything in the self-contained publish is embedded inside this one setup.exe.
; PDBs and XML documentation are not needed at runtime.
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,*.xml"

[Icons]
; Match the shortcuts RustPixel itself creates on first launch.
Name: "{userprograms}\RustPixel"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"; Comment: "RustPixel Dynamic Island & Liquid Glass Widgets"
Name: "{group}\RustPixel"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"; Comment: "Launch RustPixel"
Name: "{group}\Uninstall RustPixel"; Filename: "{app}\{#MyAppExeName}"; Parameters: "--uninstall"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"; Comment: "Uninstall RustPixel"

[Registry]
; The app's own uninstaller expects this exact per-user entry. Using it here
; avoids a second duplicate RustPixel entry in Windows Settings -> Apps.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\RustPixel"; ValueType: string; ValueName: "DisplayName"; ValueData: "{#MyAppName}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\RustPixel"; ValueType: string; ValueName: "DisplayVersion"; ValueData: "{#MyAppVersion}"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\RustPixel"; ValueType: string; ValueName: "Publisher"; ValueData: "{#MyAppPublisher}"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\RustPixel"; ValueType: string; ValueName: "InstallLocation"; ValueData: "{app}"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\RustPixel"; ValueType: string; ValueName: "DisplayIcon"; ValueData: "{app}\{#MyAppExeName}"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\RustPixel"; ValueType: string; ValueName: "UninstallString"; ValueData: """{app}\{#MyAppExeName}"" --uninstall"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\RustPixel"; ValueType: string; ValueName: "QuietUninstallString"; ValueData: """{app}\{#MyAppExeName}"" --uninstall --quiet"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\RustPixel"; ValueType: string; ValueName: "URLInfoAbout"; ValueData: "{#MyAppURL}"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\RustPixel"; ValueType: dword; ValueName: "NoModify"; ValueData: "1"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\RustPixel"; ValueType: dword; ValueName: "NoRepair"; ValueData: "1"
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Uninstall\RustPixel"; ValueType: dword; ValueName: "EstimatedSize"; ValueData: "270000"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch RustPixel"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

[Code]
procedure CleanupLegacyOpenPixel();
var
  ResultCode: Integer;
begin
  // Stop the old app and its wallpaper helper so their files unlock.
  Exec('taskkill.exe', '/F /IM OpenPixel.exe /IM OpenPlayer.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  // Remove the legacy startup value and Apps & Features entry.
  RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'OpenPixel');
  RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenPixel');

  // Remove the old Programs install folder and Start Menu shortcuts.
  DelTree(ExpandConstant('{localappdata}\Programs\OpenPixel'), True, True, True);
  DelTree(ExpandConstant('{userprograms}\OpenPixel'), True, True, True);
  DeleteFile(ExpandConstant('{userprograms}\OpenPixel.lnk'));
  // Deliberately keep {localappdata}\OpenPixel (user data); RustPixel migrates it.
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
    CleanupLegacyOpenPixel();
end;
