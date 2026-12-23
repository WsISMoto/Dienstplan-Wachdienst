; Inno-Setup-Skript für Dienstplan Wachdienst. Aufruf über bauen.ps1 (übergibt Version und Quellordner).
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef Quelle
  #define Quelle "..\publish"
#endif

[Setup]
AppId={{66E7C429-9EE3-438A-8004-07BFD8F7CA20}
AppName=Dienstplan Wachdienst
AppVersion={#AppVersion}
AppPublisher=WsISMoto
AppPublisherURL=https://github.com/WsISMoto/Dienstplan-Wachdienst
DefaultDirName={autopf}\Dienstplan-Wachdienst
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\ausgabe
OutputBaseFilename=Dienstplan-Wachdienst-Setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
LicenseFile=..\LICENSE
SetupIconFile=..\src\DienstplanWachdienst.App\dienstplan.ico
UninstallDisplayIcon={app}\Dienstplan-Wachdienst.exe
CloseApplications=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "desktopicon"; Description: "Symbol auf dem Desktop erstellen"; GroupDescription: "Zusätzliche Verknüpfungen:"; Flags: unchecked

[Files]
Source: "{#Quelle}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\DRITTLIZENZEN.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\lizenzen\*"; DestDir: "{app}\docs\lizenzen"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Dienstplan Wachdienst"; Filename: "{app}\Dienstplan-Wachdienst.exe"
Name: "{autodesktop}\Dienstplan Wachdienst"; Filename: "{app}\Dienstplan-Wachdienst.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Dienstplan-Wachdienst.exe"; Description: "Dienstplan Wachdienst starten"; Flags: nowait postinstall skipifsilent
