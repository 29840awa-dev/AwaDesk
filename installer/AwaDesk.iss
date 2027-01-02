[Setup]
AppId=AwaDesk
AppName=AwaDesk
AppVersion={#AppVersion}
VersionInfoVersion={#AppFileVersion}
AppPublisher=AwaDesk
AppPublisherURL=https://github.com/29840awa-dev/AwaDesk
AppSupportURL=https://github.com/29840awa-dev/AwaDesk/issues
AppUpdatesURL=https://github.com/29840awa-dev/AwaDesk/releases
AppMutex=AwaDesk_SingleInstance_v1
DefaultDirName={localappdata}\Programs\AwaDesk
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
DisableProgramGroupPage=yes
SetupIconFile=..\host\Assets\awadesk.ico
UninstallDisplayIcon={app}\AwaDesk.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\AwaDesk"; Filename: "{app}\AwaDesk.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\AwaDesk"; Filename: "{app}\AwaDesk.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\AwaDesk.exe"; Description: "Launch AwaDesk"; Flags: nowait postinstall skipifsilent
