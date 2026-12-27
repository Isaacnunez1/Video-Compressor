; Leve installer (Inno Setup 6). Built by CI:
;   iscc /DAppVersion=0.1.N build\installer\Leve.iss
; Installs for the person running it, without administrator rights: Leve needs none, and Windows
; doesn't let files be dropped from Explorer onto a program that has them.

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#define SourceDir "..\..\publish"

[Setup]
AppId={{0D5B7C52-9E53-4B0E-8C1E-7A46F1D3B8A2}
AppName=Leve
AppVersion={#AppVersion}
AppVerName=Leve by Noctera {#AppVersion}
AppPublisher=Noctera
AppPublisherURL=https://noctera.net/
AppUpdatesURL=https://noctera.net/
VersionInfoVersion={#AppVersion}
VersionInfoProductName=Leve by Noctera
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Leve
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
UninstallDisplayIcon={app}\Leve.exe
UninstallDisplayName=Leve by Noctera
OutputDir=..\..\installer-out
OutputBaseFilename=Leve-Setup-{#AppVersion}
SetupIconFile=..\..\src\Leve.App\Assets\Leve.ico
WizardStyle=modern
WizardImageFile=wizard-164.bmp,wizard-410.bmp
WizardSmallImageFile=small-55.bmp,small-138.bmp
Compression=lzma2/max
SolidCompression=yes
; ffmpeg.exe and ffprobe.exe are nearly the same 95 MB: a dictionary that holds both stores it only once.
LZMADictionarySize=262144
LZMAUseSeparateProcess=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
CloseApplications=force
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
WelcomeLabel1=Leve by Noctera
WelcomeLabel2=Make videos lighter, and let Claude find the best parts.%n%nYour video stays on your PC, and your original stays as it is.

[Tasks]
Name: "desktopicon"; Description: "Add a desktop shortcut"

[Files]
Source: "{#SourceDir}\Leve.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\silero_vad.onnx"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\ffmpeg.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\ffprobe.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\ffmpeg-LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\..\src\Leve.App\Assets\Fonts\OFL-*.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\third-party\NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Leve"; Filename: "{app}\Leve.exe"
Name: "{userdesktop}\Leve"; Filename: "{app}\Leve.exe"; Tasks: desktopicon
; Right-click a video, Send to, Leve.
Name: "{usersendto}\Leve"; Filename: "{app}\Leve.exe"

; Uninstalling takes the large speech download away. What Leve learned stays, for if it comes back.
[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\Noctera\Leve\engines"

[Run]
Filename: "{app}\Leve.exe"; Description: "Open Leve"; Flags: nowait postinstall skipifsilent
; A quiet update from inside Leve opens it again.
Filename: "{app}\Leve.exe"; Flags: nowait; Check: ShouldReopen

[Code]
function ShouldReopen(): Boolean;
begin
  Result := WizardSilent() and (ExpandConstant('{param:REOPEN|}') <> '');
end;
