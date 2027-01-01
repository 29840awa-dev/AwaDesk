[Setup]
AppId=AwaDesk
AppName=AwaDesk
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0.0
AppPublisher=AwaDesk
AppPublisherURL=https://github.com/29840awa-dev/AwaDesk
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

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{userprograms}\AwaDesk"; Filename: "{app}\AwaDesk.exe"; WorkingDir: "{app}"
