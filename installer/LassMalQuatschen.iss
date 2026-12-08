; Installer für „Lass mal quatschen Podcast“ – installiert ohne Administratorrechte für den aktuellen Benutzer.
; Er legt den Portable-Starter ab, der die App beim ersten Start entpackt. Updates aus der App heraus
; landen im selben Benutzerordner, die Verknüpfungen starten danach automatisch die neueste Version.
; Aufruf aus der GitHub-Action: ISCC /DAppVersion=2.6.x /DSourceExe=...\LassMalQuatschen-Portable.exe /DOutputDir=... LassMalQuatschen.iss

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceExe
  #define SourceExe "..\packages\launcher\LassMalQuatschen-Portable.exe"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

[Setup]
AppId={{6F1C2A57-9B5E-4E0B-9C1F-4A7D2B3C5E61}
AppName=Lass mal quatschen Podcast
AppVersion={#AppVersion}
AppVerName=Lass mal quatschen Podcast {#AppVersion}
AppPublisher=Lass mal quatschen
DefaultDirName={localappdata}\Programs\LassMalQuatschen
DefaultGroupName=Lass mal quatschen Podcast
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=LassMalQuatschen-Setup-{#AppVersion}-x64
SetupIconFile=..\src\SimplexSuite\Assets\AppIcon.ico
UninstallDisplayIcon={app}\LassMalQuatschen-Portable.exe
UninstallDisplayName=Lass mal quatschen Podcast
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; DestName: "LassMalQuatschen-Portable.exe"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion isreadme

[Icons]
Name: "{group}\Lass mal quatschen Podcast"; Filename: "{app}\LassMalQuatschen-Portable.exe"
Name: "{group}\{cm:UninstallProgram,Lass mal quatschen Podcast}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Lass mal quatschen Podcast"; Filename: "{app}\LassMalQuatschen-Portable.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\LassMalQuatschen-Portable.exe"; Description: "{cm:LaunchProgram,Lass mal quatschen Podcast}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Entpackte Programmversionen entfernen – Podcasts, Aufnahmen und Einstellungen im Datenordner bleiben erhalten.
Type: filesandordirs; Name: "{localappdata}\LassMalQuatschen\Portable"
Type: filesandordirs; Name: "{localappdata}\LassMalQuatschen\Updates"
