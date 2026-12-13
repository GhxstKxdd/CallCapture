#define AppName "CallCapture"
#define AppVersion "0.1.0"
#define AppPublisher "CallCapture"
#define AppExeName "CallCapture.exe"
#ifndef PublishDir
#define PublishDir "publish"
#endif

[Setup]
AppId={{1F4E6467-94D0-43ED-9E9A-1B39EF77A284}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\CallCapture
DefaultGroupName={#AppName}
OutputDir=..\artifacts
OutputBaseFilename=CallCapture-Setup-{#AppVersion}-x64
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
Name: "{group}\CallCapture"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\CallCapture"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch CallCapture"; Flags: nowait postinstall skipifsilent
