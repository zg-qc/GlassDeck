; GlassDeck 安装包脚本（Inno Setup 6）
; 构建：iscc /DAppVersion=1.0.2 GlassDeck.iss
; 输入：..\..\dist\app\（由 tools\make-release.ps1 生成，含 GlassDeck.Updater.exe）

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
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
en.ReadyLabel1=准备开始安装。
en.ReadyLabel2a=点击"安装"开始，或点击"取消"退出。
en.WelcomeLabel1=欢迎安装 [name]
en.WelcomeLabel2=这会把 [name] 装到你的电脑上。%n%n推荐按"下一步"，默认安装到当前用户目录，无需管理员权限。
en.FinishedHeadingLabel=[name] 安装完成
en.FinishedLabelNoIcons=[name] 已安装完成。

[CustomMessages]
CreateDesktopIcon=创建桌面快捷方式
AdditionalIcons=附加快捷方式：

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
{ 自包含包不依赖 .NET 运行时，所以不做运行时检查 }

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
  LegacyDir: String;
  Keep: Integer;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    { 静默卸载（/VERYSILENT）不弹窗，默认保留数据，避免卡住调用方 }
    if WizardSilent then Exit;

    DataDir := 'D:\GlassDeck\userdata';                       { 默认数据目录在 D 盘 }
    LegacyDir := ExpandConstant('{localappdata}\GlassDeck');  { 老版本/没 D 盘时的位置 }

    if DirExists(DataDir) or DirExists(LegacyDir) then
    begin
      Keep := MsgBox('是否同时删除配置、图标缓存和日志？'#13#10 +
                     '选“否”会保留它们，下次重装可以直接沿用现在的 Dock 布局和分组。',
                     mbConfirmation, MB_YESNO);
      if Keep = IDYES then   { 选“是”才删除；选“否”保留 }
      begin
        if DirExists(DataDir) then DelTree(DataDir, True, True, True);
        if DirExists(LegacyDir) then DelTree(LegacyDir, True, True, True);
      end;
    end;
  end;
end;
