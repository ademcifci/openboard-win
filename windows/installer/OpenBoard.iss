; Installer for OpenBoard for Windows (Inno Setup 6 or later).
; Build it with:  .\package.ps1 -Version 1.2.3 -Installer   (from the windows folder)
; package.ps1 stages the Release build and passes it in as SourceDir.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #error SourceDir is not set. Run package.ps1 -Installer, which stages the app and passes it in.
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
; Never change this id: it is how an upgrade finds the copy it replaces, and how Windows lists the uninstaller.
AppId={{284FCBF1-22C7-4E92-ACA5-6D7F43708033}
AppName=OpenBoard
AppVersion={#AppVersion}
AppVerName=OpenBoard {#AppVersion}
AppPublisher=OpenBoard contributors
AppPublisherURL=https://github.com/ademcifci/openboard-win
AppSupportURL=https://github.com/ademcifci/openboard-win/issues
AppUpdatesURL=https://github.com/ademcifci/openboard-win/releases
AppComments=An unofficial Windows port of OpenBoard, which was created by igorsyrbu (https://github.com/igorsyrbu/openboard)
; Installs for the current user, no administrator needed (the setup offers all users if you ask for it).
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={autopf}\OpenBoard
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
; No version in the file name, so a link to the latest release's installer never changes.
OutputBaseFilename=OpenBoard-Setup
SetupIconFile={#SourceDir}\Assets\AppIcon.ico
UninstallDisplayIcon={app}\OpenBoard.Win.exe
LicenseFile=..\..\LICENSE
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; An installed copy that is running gets closed for the upgrade (and not restarted behind your back).
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\OpenBoard"; Filename: "{app}\OpenBoard.Win.exe"
Name: "{autodesktop}\OpenBoard"; Filename: "{app}\OpenBoard.Win.exe"; Tasks: desktopicon

; The "Start with Windows" setting writes this value; uninstalling removes it so nothing launches a missing exe.
[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "OpenBoard"; ValueType: none; Flags: uninsdeletevalue

[Run]
Filename: "{app}\OpenBoard.Win.exe"; Description: "Start OpenBoard"; Flags: nowait postinstall skipifsilent

[Code]
// The uninstaller removes the program only. Projects live in the user's own data folder and stay.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usDone) and not UninstallSilent then
    MsgBox('OpenBoard was removed. Your projects were not deleted: they are still in ' +
      ExpandConstant('{localappdata}') + '\OpenBoard.', mbInformation, MB_OK);
end;
