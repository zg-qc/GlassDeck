; GlassDeck 安装包脚本（Inno Setup 6）
; 构建：iscc GlassDeck.iss
; 输入：..\..\dist\app\（由 tools\make-release.ps1 发布生成）

#define AppVersion "1.0.1"
#define AppName "GlassDeck"

[Setup]
AppId={{8E2F0D9A-37B4-4B77-9C1B-6C6B9E2F51A1}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=GlassDeck
AppPublisherURL=https://example.com/glassdeck
DefaultDirName={localappdata}\Programs\GlassDeck
DefaultGroupName=GlassDeck
DisableProgramGroupPage=yes
DisableWelcomePage=no
LicenseFile=..\..\dist\LICENSE.txt
OutputDir=..\..\dist
OutputBaseFilename=GlassDeck-Setup-{#AppVersion}
SetupIconFile=..\GlassDeck.App\Assets\GlassDeck.ico
UninstallDisplayIcon={app}\GlassDeck.exe
UninstallDisplayName={#AppName} {#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
CloseApplications=yes
RestartApplications=no
AllowNoIcons=yes
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription=GlassDeck 桌面玻璃坞安装程序

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Messages]
en.BeveledLabel=GlassDeck
en.CreateDesktopIcon=创建桌面快捷方式
en.AdditionalIcons=附加快捷方式：
en.ReadyLabel1=准备开始安装。
en.ReadyLabel2a=点击"安装"开始，或点击"取消"退出。
en.WelcomeLabel1=欢迎安装 [name]
en.WelcomeLabel2=这会把 [name] 装到你的电脑上。%n%n推荐按"下一步"，默认安装到当前用户目录，无需管理员权限。
en.FinishedHeadingLabel=[name] 安装完成
en.FinishedLabelNoIcons=[name] 已安装完成。

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "开机自动启动（登录后延迟加载，不抢占开机速度）"; GroupDescription: "启动项："

[Files]
Source: "..\..\dist\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\..\dist\README.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\..\dist\LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\GlassDeck"; Filename: "{app}\GlassDeck.exe"
Name: "{group}\卸载 GlassDeck"; Filename: "{uninstallexe}"
Name: "{autodesktop}\GlassDeck"; Filename: "{app}\GlassDeck.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "GlassDeck"; ValueData: """{app}\GlassDeck.exe"" --startup"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\GlassDeck.exe"; Description: "立即启动 GlassDeck"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "taskkill.exe"; Parameters: "/IM GlassDeck.exe /F"; Flags: runhidden; RunOnceId: "KillDeck"

[Code]
function DotnetDesktopRuntimePresent(): Boolean;
begin
  { 只做粗检：Program Files\dotnet\shared\Microsoft.WindowsDesktop.App 存在即视为有桌面运行时 }
  Result := DirExists(ExpandConstant('{pf}\dotnet\shared\Microsoft.WindowsDesktop.App'));
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  if not DotnetDesktopRuntimePresent() then
  begin
    if MsgBox('没有检测到 .NET 8/9 桌面运行时。'#13#10 +
              '可以继续安装，但程序可能无法启动；也可以改用"自带运行时"的便携包。'#13#10#13#10 +
              '仍要继续吗？', mbConfirmation, MB_YESNO) = IDNO then
      Result := False;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ConfigDir: String;
  Keep: Integer;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    ConfigDir := ExpandConstant('{localappdata}\GlassDeck');
    if DirExists(ConfigDir) then
    begin
      Keep := MsgBox('是否同时删除配置、图标缓存与日志？'#13#10 +
                     '（保留它们，下次重装可以直接沿用你的 Dock 布局）',
                     mbConfirmation, MB_YESNO);
      if Keep = IDNO then
        DelTree(ConfigDir, True, True, True);
    end;
  end;
end;
