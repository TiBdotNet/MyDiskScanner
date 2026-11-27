; Installeur Windows de MyDiskScanner (Inno Setup 6.3 ou plus récent)
;
; Compilation (après dotnet publish) :
;   iscc /DAppVersion=1.0.0 /DArch=x64 /DPublishDir=..\publish\win-x64 installer\MyDiskScanner.iss
;
; Arch : x64 ou arm64. Le setup est écrit dans OutputDir (dist\ par défaut).

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef Arch
  #define Arch "x64"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish\win-" + Arch
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define AppName "MyDiskScanner"
#define AppExe "MyDiskScanner.exe"
#define AppPublisher "ThinkInBytes"
#define AppUrl "https://github.com/TiBdotNet/Mydiskscanner"

[Setup]
; Ne jamais changer AppId : il relie les mises à jour et la désinstallation.
AppId={{6F1E2B7C-3D4A-4C8E-9B5F-2A7D1E0C9F43}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Par défaut pour l'utilisateur courant (pas d'UAC) ; une boîte de dialogue
; propose d'installer pour tous les utilisateurs (Program Files, admin).
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
MinVersion=10.0
LicenseFile=..\LICENCE.md
SetupIconFile=..\src\MyDiskScanner\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
OutputDir={#OutputDir}
OutputBaseFilename={#AppName}-{#AppVersion}-{#Arch}-setup
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
ChangesAssociations=yes

[Languages]
; Les noms sont les codes de langue de l'app (src/MyDiskScanner/Lang/*.json),
; sauf « ptbr », ramené à « pt » dans AppLang().
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "pt"; MessagesFile: "compiler:Languages\Portuguese.isl"
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "nl"; MessagesFile: "compiler:Languages\Dutch.isl"
Name: "da"; MessagesFile: "compiler:Languages\Danish.isl"
Name: "fi"; MessagesFile: "compiler:Languages\Finnish.isl"
Name: "nb"; MessagesFile: "compiler:Languages\Norwegian.isl"
Name: "sv"; MessagesFile: "compiler:Languages\Swedish.isl"
Name: "pl"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "cs"; MessagesFile: "compiler:Languages\Czech.isl"
Name: "hu"; MessagesFile: "compiler:Languages\Hungarian.isl"
Name: "tr"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "uk"; MessagesFile: "compiler:Languages\Ukrainian.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "ko"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"

[CustomMessages]
ContextMenu=Add "Scan with MyDiskScanner" to the folder and drive right-click menu
ScanWith=Scan with MyDiskScanner
fr.ContextMenu=Ajouter « Analyser avec MyDiskScanner » au clic droit des dossiers et lecteurs
fr.ScanWith=Analyser avec MyDiskScanner

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "contextmenu"; Description: "{cm:ContextMenu}"

[Files]
Source: "{#PublishDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENCE.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; HKA = HKCU pour une installation utilisateur, HKLM pour tous les utilisateurs.
; Langue choisie dans l'installeur : l'app l'utilise tant qu'aucune langue n'a été choisie dans l'app.
Root: HKA; Subkey: "Software\{#AppName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\{#AppName}"; ValueType: string; ValueName: "Language"; ValueData: "{code:AppLang}"; Check: ShouldStoreLang
Root: HKA; Subkey: "Software\{#AppName}"; ValueType: none; ValueName: "Language"; Flags: deletevalue; Check: not ShouldStoreLang
Root: HKA; Subkey: "Software\Classes\Directory\shell\{#AppName}"; ValueType: string; ValueName: ""; ValueData: "{cm:ScanWith}"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\{#AppName}"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"""; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Directory\shell\{#AppName}\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Drive\shell\{#AppName}"; ValueType: string; ValueName: ""; ValueData: "{cm:ScanWith}"; Flags: uninsdeletekey; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Drive\shell\{#AppName}"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\{#AppExe}"""; Tasks: contextmenu
Root: HKA; Subkey: "Software\Classes\Drive\shell\{#AppName}\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExe}"" ""%1"""; Tasks: contextmenu

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Réglages de l'app (thème, langue, mode de taille)
Type: filesandordirs; Name: "{localappdata}\{#AppName}"
; Bibliothèques natives extraites par l'exécutable autonome au lancement
Type: filesandordirs; Name: "{%TEMP}\.net\{#AppName}"

[Code]
function AppLang(Param: String): String;
begin
  Result := ActiveLanguage;
  if Result = 'ptbr' then Result := 'pt';
end;

// L'installeur n'existe pas en grec, roumain ni chinois : il s'affiche alors en anglais.
// Dans ce cas on n'impose pas « en », et l'app suit la langue de Windows.
function ShouldStoreLang: Boolean;
var
  Primary: Integer;
begin
  Primary := GetUILanguage and $3FF;
  Result := not ((ActiveLanguage = 'en') and ((Primary = $04) or (Primary = $08) or (Primary = $18)));
end;
