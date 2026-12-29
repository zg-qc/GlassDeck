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
ShowLanguageDialog=no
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
Name: "zh"; MessagesFile: "ChineseSimplified.isl"

[Messages]
zh.BeveledLabel=GlassDeck
zh.ReadyLabel1=准备开始安装。
zh.ReadyLabel2a=点击"安装"开始，或点击"取消"退出。
zh.WelcomeLabel1=欢迎安装 [name]
zh.WelcomeLabel2=这会把 [name] 装到你的电脑上。%n%n推荐按"下一步"，默认安装到当前用户目录，无需管理员权限。
zh.FinishedHeadingLabel=[name] 安装完成
zh.FinishedLabelNoIcons=[name] 已安装完成。

[CustomMessages]
CreateDesktopIcon=创建桌面快捷方式
AdditionalIcons=附加快捷方式：

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "开机自动启动（登录后延迟加载，不抢占开机速度）"; GroupDescription: "启动项："

[InstallDelete]
; 1.0.3 是自包含包，安装目录里有一整套 .NET 运行时；1.0.4 起改成框架依赖，这些文件必须清掉，
; 否则 apphost 会优先加载旧的 hostfxr/coreclr，新程序根本起不来（表现为双击没反应）。
; 只删安装目录里的运行时文件，配置和图标缓存都在数据目录，不受影响。
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\createdump.exe"
Type: filesandordirs; Name: "{app}\zh-Hans"
Type: filesandordirs; Name: "{app}\cs"
Type: filesandordirs; Name: "{app}\de"
Type: filesandordirs; Name: "{app}\es"
Type: filesandordirs; Name: "{app}\fr"
Type: filesandordirs; Name: "{app}\it"
Type: filesandordirs; Name: "{app}\ja"
Type: filesandordirs; Name: "{app}\ko"
Type: filesandordirs; Name: "{app}\pl"
Type: filesandordirs; Name: "{app}\pt-BR"
Type: filesandordirs; Name: "{app}\ru"
Type: filesandordirs; Name: "{app}\tr"
Type: filesandordirs; Name: "{app}\zh-Hant"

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
Filename: "{app}\GlassDeck.exe"; Description: "立即启动 GlassDeck"; Flags: nowait postinstall skipifsilent; Check: HasDotnetDesktop8

[UninstallRun]
; 先把进程关掉，再让程序自己把系统桌面还原（桌面图标放回来、任务栏区域恢复正常）。
; 顺序不能反：程序还在跑的话，它每秒一次的避让逻辑会把刚恢复的任务栏又藏回去。
Filename: "taskkill.exe"; Parameters: "/IM GlassDeck.exe /F"; Flags: runhidden; RunOnceId: "KillDeck"
Filename: "{app}\GlassDeck.exe"; Parameters: "--restore-desktop"; Flags: runhidden; RunOnceId: "RestoreDesktop"

[UninstallDelete]
; 程序自己会在「启动」文件夹放一个兜底快捷方式，卸载时一起清掉
Type: files; Name: "{userappdata}\Microsoft\Windows\Start Menu\Programs\Startup\GlassDeck.lnk"

[Code]
const
  RuntimeUrl = 'https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe';

{ 判断某个 shared\Microsoft.WindowsDesktop.App 目录下有没有 8.x 版本目录 }
function HasDesktopRuntimeIn(BaseDir: String): Boolean;
var
  Rec: TFindRec;
begin
  Result := False;
  if BaseDir = '' then Exit;
  if FindFirst(AddBackslash(BaseDir) + '8.*', Rec) then
  begin
    try
      while True do
      begin
        if (Rec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
        begin
          Result := True;
          Break;
        end;
        if not FindNext(Rec) then Break;
      end;
    finally
      FindClose(Rec);
    end;
  end;
end;

{ 检测 .NET 8 桌面运行时：优先注册的标准位置，其次 DOTNET_ROOT（便携/自定义安装） }
function HasDotnetDesktop8(): Boolean;
begin
  Result :=
       HasDesktopRuntimeIn(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App'))
    or HasDesktopRuntimeIn(ExpandConstant('{commonpf}\dotnet\shared\Microsoft.WindowsDesktop.App'))
    or HasDesktopRuntimeIn(ExpandConstant('{localappdata}\Microsoft\dotnet\shared\Microsoft.WindowsDesktop.App'))
    or HasDesktopRuntimeIn(ExpandConstant('{%DOTNET_ROOT}\shared\Microsoft.WindowsDesktop.App'));
end;

{ 缺运行时：先讲清楚“装完还得装一次运行时”，并直接给下载页 }
function InitializeSetup(): Boolean;
var
  ErrorCode: Integer;
  Msg: String;
begin
  Result := True;
  if HasDotnetDesktop8() then Exit;

  Msg := '没有检测到 .NET 8 桌面运行时（x64）。' + #13#10 + #13#10 +
         'GlassDeck 采用“框架依赖”发布，体积只有几 MB，但需要这台电脑装有 .NET 8 桌面运行时才能启动。' + #13#10 + #13#10 +
         '安装包会照常把程序装好（不会失败），装完运行时就能用，配置不会丢。' + #13#10 + #13#10 +
         '要现在打开下载页吗？约 55MB，装完回来自动生效。';
  if MsgBox(Msg, mbConfirmation, MB_YESNO) = IDYES then
    ShellExec('open', RuntimeUrl, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;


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
