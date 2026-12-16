#define AppName "CallCapture Auto"
#define AppVersion "1.7.2"
#define AppPublisher "CallCapture"
#define AppExeName "CallCaptureAuto.exe"
#ifndef PublishDir
#define PublishDir "publish"
#endif

[Setup]
AppId={{E8117AD0-39E1-4E15-B0E1-FA9DD4A37172}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\CallCapture Auto
DefaultGroupName={#AppName}
OutputDir=..\artifacts
OutputBaseFilename=CallCapture-Auto-Setup-{#AppVersion}-x64
ArchitecturesInstallIn64BitMode=x64
ArchitecturesAllowed=x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
UninstallDisplayIcon={app}\{#AppExeName}

[Files]
Source: "..\{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\CallCapture Auto"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\CallCapture Auto"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch CallCapture"; Flags: nowait postinstall skipifsilent

