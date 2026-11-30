[Setup]
AppId=BrutalForge.Editor
AppName=BrutalForge Editor
AppVersion={#ReleaseVersion}
AppPublisher=BrutalForge
AppPublisherURL=https://github.com/TheosCreation/BrutalForge
AppUpdatesURL=https://github.com/TheosCreation/BrutalForge/releases
DefaultDirName={localappdata}\Programs\BrutalForge
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
CloseApplications=no
RestartApplications=no
UninstallDisplayIcon={app}\Versions\{#ReleaseVersion}\BrutalForge.Editor.exe
SetupIconFile={#EditorPath}\Branding\engine-icon.ico
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Files]
Source: "{#EditorPath}\*"; DestDir: "{app}\Versions\{#ReleaseVersion}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\BrutalForge Editor"; Filename: "{app}\Versions\{#ReleaseVersion}\BrutalForge.Editor.exe"

[Run]
Filename: "{app}\Versions\{#ReleaseVersion}\BrutalForge.Editor.exe"; Description: "Launch BrutalForge Editor"; Flags: nowait postinstall skipifsilent
