; Roomier installer (Inno Setup 6). Per-user install, no admin prompt.
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif

[Setup]
AppId={{3C6E3A2D-F208-4E0D-B281-6B8DE69B8587}
AppName=Roomier
AppVersion={#AppVersion}
AppPublisher=Ferily
AppPublisherURL=https://github.com/FerilySunlight/Roomier
AppSupportURL=https://github.com/FerilySunlight/Roomier/issues
DefaultDirName={localappdata}\Programs\Roomier
DefaultGroupName=Roomier
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=Roomier-Setup
SetupIconFile=..\src\Roomier\Assets\roomier.ico
UninstallDisplayIcon={app}\Roomier.exe
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\dist\publish\Roomier.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\Roomier"; Filename: "{app}\Roomier.exe"
Name: "{autodesktop}\Roomier"; Filename: "{app}\Roomier.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Roomier.exe"; Description: "Launch Roomier"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\Roomier.exe"; Parameters: "--uninstall"; Flags: runhidden waituntilterminated; RunOnceId: "RoomierBackground"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "Roomier"; Flags: dontcreatekey uninsdeletevalue
