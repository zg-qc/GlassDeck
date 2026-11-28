# GlassDeck

Windows 桌面玻璃坞：悬浮 Dock + 应用面板 + 托盘常驻，静态快照毛玻璃（不用实时模糊，空闲不吃 CPU）。
WPF / .NET 8，主程序 + 独立更新器。

## 下载

到 [Releases](https://github.com/zg-qc/GlassDeck/releases/latest) 下载最新的 `GlassDeck-Setup-x.y.z.exe`
双击安装（推荐），或者下 `GlassDeck-x.y.z.zip` 解压到任意目录（别放 C 盘根目录）后双击 `GlassDeck.exe`。

程序是框架依赖包（几 MB）：需要 **Windows 10 1903 / 11（x64）+ .NET 8 桌面运行时**
（[下载](https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe)）。安装包会自动检测，缺了会提示并打开下载页；
装好运行时再启动程序即可，配置不会丢。

## 升级

程序里「…」菜单 → 检查更新，或 设置 → 外观 → 更新 → 立即检查更新。
会自动下载、校验 sha256、退出、替换文件、重新启动；失败会回滚到旧版本并告诉你怎么做。

也可以手动：下载新 zip，解压覆盖旧目录。配置、图标缓存、Dock 布局都在数据目录里，覆盖不会丢
（默认 `D:\GlassDeck\userdata`，可用环境变量 `GLASSDECK_DATA` 改）。

## 从源码构建

需要 .NET 8 SDK：

```powershell
dotnet build src\GlassDeck.App\GlassDeck.App.csproj -c Release
dotnet build src\GlassDeck.Updater\GlassDeck.Updater.csproj -c Release
```

发版（默认框架依赖小包 + 生成 update.json + sha256；`-SelfContained` 改出自包含大包）：

```powershell
pwsh -File tools\make-release.ps1 -Version 1.1.0
```

安装目录结构大变（例如自包含 → 框架依赖）时，带上一个旧包，脚本会生成 `remove.txt`，
更新器按它先备份再删掉旧包多余的文件，安装目录不会越更越大：

```powershell
pwsh -File tools\make-release.ps1 -Version 1.0.4 -OldZip dist\GlassDeck-1.0.3.zip
```

## 结构

- `src\GlassDeck.App` 主程序（Dock / 面板 / 设置 / 托盘 / 更新检查）
- `src\GlassDeck.Updater` 独立更新器（.NET Framework 4.8，等退出 → 备份 → 覆盖 → 删旧文件 → 失败回滚）
- `src\GlassDeck.Setup` Inno Setup 安装脚本（可选）
- `tools\make-release.ps1` 发版脚本
- `data\AppGroups.tsv` 应用分组规则
- `方案.md` 设计与变更记录

## 许可

个人项目，第三方应用图标版权归各自应用所有。
