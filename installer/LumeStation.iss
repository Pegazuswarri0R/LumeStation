; LumeStation Official Windows Installer Script (Inno Setup 6)
; Compiles a self-contained installer (NO .NET runtime needed on target PC!)
; Supports silent auto-update with automatic restart (/SILENT /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS)

#ifndef MyAppVersion
  #define MyAppVersion "4.1.6"
#endif

[Setup]
AppId={{8D6B4F29-2E4C-4B7A-9C3E-71A5F092D4E1}
AppName=LumeStation
AppVersion={#MyAppVersion}
AppVerName=LumeStation v{#MyAppVersion}
AppPublisher=Pegazuswarri0R
AppPublisherURL=https://github.com/Pegazuswarri0R/LumeStation
AppSupportURL=https://github.com/Pegazuswarri0R/LumeStation/issues
AppUpdatesURL=https://github.com/Pegazuswarri0R/LumeStation/releases
DefaultDirName={autopf}\LumeStation
DefaultGroupName=LumeStation
AllowNoIcons=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\releases
OutputBaseFilename=LumeStation-v{#MyAppVersion}-Setup
SetupIconFile=..\assets\lume.ico
UninstallDisplayIcon={app}\LumeStation.exe
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=yes

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Criar atalho na Área de Trabalho"; GroupDescription: "Atalhos adicionais:"; Flags: checkedonce
Name: "startupicon"; Description: "Iniciar LumeStation automaticamente com o Windows"; GroupDescription: "Inicialização:"; Flags: unchecked

#ifndef SourceDir
  #define SourceDir "..\LumeStation PORTABLE"
#endif

[Files]
; Copies the entire self-contained win-x64 publish output EXCEPT Data\, archives and portable.flag
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "Data\*,Data,Data.*,*.rar,*.zip,portable.flag"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\CHANGELOG.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\MANUAL.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\LumeStation"; Filename: "{app}\LumeStation.exe"; IconFilename: "{app}\assets\lume.ico"
Name: "{group}\Desinstalar LumeStation"; Filename: "{uninstallexe}"
Name: "{autodesktop}\LumeStation"; Filename: "{app}\LumeStation.exe"; IconFilename: "{app}\assets\lume.ico"; Tasks: desktopicon
Name: "{userstartup}\LumeStation"; Filename: "{app}\LumeStation.exe"; IconFilename: "{app}\assets\lume.ico"; Tasks: startupicon

[Run]
Filename: "{app}\LumeStation.exe"; Description: "Abrir LumeStation agora"; Flags: nowait postinstall skipifsilent
; Ensures silent auto-update always relaunches LumeStation cleanly after replacing files!
Filename: "{app}\LumeStation.exe"; Flags: nowait postinstall runasoriginaluser; Check: WizardSilent
