; Inno Setup script for RubiksTrans.
; Build it with installer\build-installer.ps1, which publishes the app first and passes
; AppVersion, ReleaseName and the publish/output folders on the ISCC command line.

#ifndef AppVersion
  #define AppVersion "1.0.0-Alpha1"
#endif
#ifndef ReleaseName
  #define ReleaseName "v1.0.0-Alpha1-Release"
#endif
#ifndef PublishDir
  #define PublishDir "..\build-check\release\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\build-check\release"
#endif

[Setup]
AppId={{6F3E2A41-9C1B-4D7E-8A52-2B7C1E0D9F43}
AppName=RubiksTrans
AppVersion={#AppVersion}
AppVerName=RubiksTrans {#AppVersion}
AppPublisher=Zytrel
AppPublisherURL=https://github.com/Zytrel/RubiksTrans
AppSupportURL=https://github.com/Zytrel/RubiksTrans/issues
VersionInfoVersion=1.0.0.0
VersionInfoProductVersion=1.0.0.0
VersionInfoProductTextVersion={#AppVersion}
DefaultDirName={autopf}\RubiksTrans
DefaultGroupName=RubiksTrans
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=RubiksTrans-Setup-{#ReleaseName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
UninstallDisplayIcon={app}\RubiksTrans.exe
UninstallDisplayName=RubiksTrans {#AppVersion}

[Languages]
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\RubiksTrans"; Filename: "{app}\RubiksTrans.exe"
Name: "{group}\{cm:UninstallProgram,RubiksTrans}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\RubiksTrans"; Filename: "{app}\RubiksTrans.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\RubiksTrans.exe"; Description: "{cm:LaunchProgram,RubiksTrans}"; Flags: nowait postinstall skipifsilent
