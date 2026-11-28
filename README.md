# GlassDeck

Windows 桌面玻璃坞：悬浮 Dock + 应用面板 + 托盘常驻，静态快照毛玻璃（不用实时模糊，空闲不吃 CPU）。
WPF / .NET 8，主程序 + 独立更新器。

## 下载

到 [Releases](https://github.com/zg-qc/GlassDeck/releases/latest) 下载最新的 `GlassDeck-x.y.z.zip`，
解压到任意目录（别放 C 盘根目录），双击 `GlassDeck.exe` 即可。自包含包，不需要另外装 .NET 运行时。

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

发版（自包含打包 + 生成 update.json + sha256）：

```powershell
pwsh -File tools\make-release.ps1 -Version 1.1.0
```

## 结构

- `src\GlassDeck.App` 主程序（Dock / 面板 / 设置 / 托盘 / 更新检查）
- `src\GlassDeck.Updater` 独立更新器（等退出 → 备份 → 覆盖 → 失败回滚）
- `src\GlassDeck.Setup` Inno Setup 安装脚本（可选）
- `tools\make-release.ps1` 发版脚本
- `data\AppGroups.tsv` 应用分组规则
- `方案.md` 设计与变更记录

## 许可

个人项目，第三方应用图标版权归各自应用所有。
