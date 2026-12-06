#define MyAppName "FluentMPV"
#ifndef MyAppVersion
#define MyAppVersion "1.0.0"
#endif
#define MyAppPublisher "dyucode"
#define MyAppURL "https://github.com/dyucode/FluentMPV"
#define MyAppExeName "FluentMPV.exe"
#define MyAppProgId "FluentMPV.Media"
#define PublishDir "..\publish\win-x64"

[Setup]
AppId={{8D6B5F2E-3B2F-4F7E-9A51-7E4C9C1F3A90}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
LicenseFile=..\LICENSE
OutputDir=..\dist
OutputBaseFilename=FluentMPV-Setup-{#MyAppVersion}-x64
SetupIconFile=..\assets\FluentMPV.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ChangesAssociations=yes
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern dynamic
DisableProgramGroupPage=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "associate"; Description: "Register FluentMPV as a Windows Default Video Player (MP4, MKV, MOV, WEBM, AVI, etc.)"; GroupDescription: "Windows Integration:"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; App Paths (allows launching 'FluentMPV' from Win+R / Shell)
Root: HKA; Subkey: "Software\Microsoft\Windows\CurrentVersion\App Paths\{#MyAppExeName}"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Microsoft\Windows\CurrentVersion\App Paths\{#MyAppExeName}"; ValueType: string; ValueName: "Path"; ValueData: "{app}"; Flags: uninsdeletekey

; ProgID definition
Root: HKA; Subkey: "Software\Classes\{#MyAppProgId}"; ValueType: string; ValueName: ""; ValueData: "FluentMPV Media File"; Flags: uninsdeletekey; Tasks: associate
Root: HKA; Subkey: "Software\Classes\{#MyAppProgId}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"",0"; Tasks: associate
Root: HKA; Subkey: "Software\Classes\{#MyAppProgId}\shell\open"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#MyAppName}"; Tasks: associate
Root: HKA; Subkey: "Software\Classes\{#MyAppProgId}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: associate

; Applications entry for "Open with" menu
Root: HKA; Subkey: "Software\Classes\Applications\{#MyAppExeName}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#MyAppName}"; Flags: uninsdeletekey; Tasks: associate
Root: HKA; Subkey: "Software\Classes\Applications\{#MyAppExeName}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"",0"; Tasks: associate
Root: HKA; Subkey: "Software\Classes\Applications\{#MyAppExeName}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: associate

; Windows 10/11 Default Apps Capabilities registration
Root: HKA; Subkey: "Software\{#MyAppName}\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#MyAppName}"; Flags: uninsdeletekey; Tasks: associate
Root: HKA; Subkey: "Software\{#MyAppName}\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "Modern, native Windows 11 video player built with WinUI 3 and libmpv."; Tasks: associate
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "{#MyAppName}"; ValueData: "Software\{#MyAppName}\Capabilities"; Flags: uninsdeletevalue; Tasks: associate

; Register Video & Audio Extensions in Capabilities + OpenWithProgids
#define RegisterExt(str Ext) \
  "Root: HKA; Subkey: ""Software\" + MyAppName + "\Capabilities\FileAssociations""; ValueType: string; ValueName: """ + Ext + """; ValueData: """ + MyAppProgId + """; Tasks: associate" + NewLine + \
  "Root: HKA; Subkey: ""Software\Classes\" + Ext + "\OpenWithProgids""; ValueType: none; ValueName: """ + MyAppProgId + """; Flags: uninsdeletevalue; Tasks: associate" + NewLine + \
  "Root: HKA; Subkey: ""Software\Classes\Applications\" + MyAppExeName + "\SupportedTypes""; ValueType: string; ValueName: """ + Ext + """; ValueData: """"; Tasks: associate" + NewLine

#emit RegisterExt(".mp4")
#emit RegisterExt(".mkv")
#emit RegisterExt(".avi")
#emit RegisterExt(".mov")
#emit RegisterExt(".wmv")
#emit RegisterExt(".flv")
#emit RegisterExt(".webm")
#emit RegisterExt(".m4v")
#emit RegisterExt(".ts")
#emit RegisterExt(".m2ts")
#emit RegisterExt(".mts")
#emit RegisterExt(".mpg")
#emit RegisterExt(".mpeg")
#emit RegisterExt(".vob")
#emit RegisterExt(".3gp")
#emit RegisterExt(".ogv")
#emit RegisterExt(".rmvb")
#emit RegisterExt(".mp3")
#emit RegisterExt(".flac")
#emit RegisterExt(".wav")
#emit RegisterExt(".aac")
#emit RegisterExt(".ogg")
#emit RegisterExt(".m4a")
#emit RegisterExt(".opus")

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
Filename: "ms-settings:defaultapps?registeredAppUser={#MyAppName}"; Description: "Open Windows Default Apps settings to set FluentMPV as default"; Flags: shellexec postinstall skipifsilent unchecked; Tasks: associate
