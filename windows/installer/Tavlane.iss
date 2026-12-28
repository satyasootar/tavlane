; The Windows installer, built by Inno Setup 6:
;   ISCC /DVersion=1.2.1 /DArch=x64 /DSource=<published app folder> /O<output folder> Tavlane.iss
; It installs for the current user, without administrator rights, into a folder the app's own
; update check can write to. The data in %APPDATA%\Tavlane is not touched, here or by the uninstaller.
#ifndef Version
  #define Version "0.0.0"
#endif
#ifndef Arch
  #define Arch "x64"
#endif
#ifndef Source
  #define Source "..\..\dist\Tavlane-windows-" + Arch
#endif

[Setup]
AppId={{6F0B8E6C-6C0E-4F4B-9D5B-7A1E2C7D4B11}
AppName=Tavlane
AppVersion={#Version}
AppPublisher=satyasootar
AppPublisherURL=https://github.com/satyasootar/tavlane
DefaultDirName={localappdata}\Programs\Tavlane
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
OutputBaseFilename=Tavlane-Setup-{#Arch}
SetupIconFile=..\src\Tavlane.App\Assets\Tavlane.ico
UninstallDisplayIcon={app}\Tavlane.exe
UninstallDisplayName=Tavlane
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\Tavlane"; Filename: "{app}\Tavlane.exe"
Name: "{autodesktop}\Tavlane"; Filename: "{app}\Tavlane.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Tavlane.exe"; Description: "{cm:LaunchProgram,Tavlane}"; Flags: nowait postinstall skipifsilent
