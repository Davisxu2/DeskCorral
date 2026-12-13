; DeskCorral 免管理员 UAC 个人安装脚本（Inno Setup 6）
; 特点：
; 1. PrivilegesRequired=lowest（安装至 %LocalAppData%\Programs\DeskCorral），全程零 UAC 弹窗；
; 2. 彻底避免管理员权限 UIPI 导致无法从普通资源管理器拖入文件；
; 3. 卸载时自动执行 DeskCorral.exe --uninstall-cleanup，确保 100% 恢复桌面图标并保留用户配置。

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif

#ifndef PublishDir
  #define PublishDir "..\src\DeskCorral\bin\Release\Publish-Standalone"
#endif

[Setup]
AppId={{8D6B4F7A-9C35-48E9-A31F-7B1A8D5E2901}
AppName=DeskCorral
AppVersion={#MyAppVersion}
AppPublisher=DeskCorral
DefaultDirName={localappdata}\Programs\DeskCorral
DefaultGroupName=DeskCorral
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
OutputDir=..\artifacts\installer
OutputBaseFilename=DeskCorral-Setup-{#MyAppVersion}-win-x64
SetupIconFile=..\src\DeskCorral\Resources\app.ico
UninstallDisplayIcon={app}\DeskCorral.exe
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务："
Name: "autostart"; Description: "开机自动启动（推荐）"; GroupDescription: "附加任务："

; 从旧名 OpenFences 覆盖升级（AppId 不变）：清掉旧程序与快捷方式，用户配置由程序首次启动时迁移
[InstallDelete]
Type: files; Name: "{app}\OpenFences.exe"
Type: files; Name: "{autoprograms}\OpenFences.lnk"
Type: files; Name: "{autodesktop}\OpenFences.lnk"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\DeskCorral"; Filename: "{app}\DeskCorral.exe"
Name: "{autodesktop}\DeskCorral"; Filename: "{app}\DeskCorral.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "DeskCorral"; ValueData: """{app}\DeskCorral.exe"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\DeskCorral.exe"; Description: "立即启动 DeskCorral"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\DeskCorral.exe"; Parameters: "--uninstall-cleanup"; RunOnceId: "DeskCorralCleanup"; Flags: runhidden waituntilterminated skipifdoesntexist
