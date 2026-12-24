# 多屏桌面整理器 · Desktop Layout Organizer

给经常在笔记本和外接显示器之间切换的 Windows 用户。回到工位，常用软件和项目文件夹可以回到大屏右侧。拔掉显示器，格子会切回你在笔记本上摆好的位置。

**[下载 Windows 安装包](https://github.com/jinhanchen/desktop-layout-organizer/releases/latest/download/DesktopLayoutOrganizer-Setup.exe)**　·　[让 AI Agent 安装](AGENT_INSTALL.md)　·　[版本与校验文件](https://github.com/jinhanchen/desktop-layout-organizer/releases/latest)

支持 64 位 Windows 10 / 11，需 .NET Framework 4.8 或更高版本。安装范围为当前用户。项目维护者 [@jinhanchen](https://github.com/jinhanchen)。

## 交给 AI Agent 安装

把下面这段话复制给能操作你 Windows 电脑的 Agent。

> 请帮我安装 jinhanchen/desktop-layout-organizer 的最新正式版。先阅读 https://github.com/jinhanchen/desktop-layout-organizer/blob/main/AGENT_INSTALL.md 。从该仓库的 GitHub Releases 下载匹配版本的 Windows 安装包，核对 SHA-256 后为当前用户静默安装。保留现有文件和布局，不要关闭其他软件、提升权限或绕过系统保护。验证开始菜单、程序版本和卸载入口，告诉我从哪里打开。若已安装相同版本，只做验证。先不要启动程序或更改我的登录启动设置。

## 自己安装

1. 下载上方的 **DesktopLayoutOrganizer-Setup.exe**。无需安装 Git、Node.js 或开发工具。安装包未做代码签名，请核对发布来源和 [SHA-256](https://github.com/jinhanchen/desktop-layout-organizer/releases/latest/download/SHA256SUMS.txt)。遇到系统拦截时先停止。
2. 如果旧版正在运行，先右键托盘图标选择「退出」。双击安装包，按提示安装。安装完成后可从开始菜单打开「多屏桌面整理器」。
3. 第一次使用时，把文件夹或快捷方式拖进「常用」格子。拖动标题栏移动格子，拖边缘调整大小，点击左上角图标更换标志。
4. 单独使用笔记本时摆一次，接上外屏后再摆一次。之后切换屏幕组合，程序会等显示配置稳定后恢复相应布局。双击托盘图标可打开管理面板。

## 能做什么

| 需求 | 操作与结果 |
| --- | --- |
| 同一批项目在不同屏幕上有不同排布 | 各显示配置分别保存格子的位置、尺寸、图标大小和折叠状态。分组成员跨配置共享。空间不足时可从托盘切换「布局页面」。 |
| 把应用、文档和文件夹分开 | 拖入格子收纳，拖动图标调整顺序或移到另一组。格子只保存引用，原文件留在原处。支持图标和列表两种显示方式。 |
| 在桌面查找和操作文件 | 双击打开，F2 重命名，右键调出 Windows 文件菜单。托盘里的「查找项目」支持键盘选择。格子管理页单击项目就能打开。 |
| 从资源管理器拖入项目 | 选择托盘菜单「临时置顶格子（8 秒）」，拖入后格子自动回到桌面层。 |
| 保存工作、演示等多套布局 | 在「布局」页保存，点「详情」先核对屏幕和格子。点击已保存的布局卡片会尝试应用它。 |
| 保留清爽的桌面 | 设置中可隐藏已收纳项目的桌面图标。托盘里的「桌面窗口（预览）」是可选功能，提供独立桌面图标层和框选交互。 |

**只想移出格子？** 先选中图标，再点格子标题栏「…」中的「从格子移除…的引用」。Windows 文件菜单里的「删除」会删除对应的文件、文件夹或快捷方式。

## 使用前需要知道

- 首次正常打开后，默认启用登录启动、自适应布局和隐藏已收纳图标。可在管理面板「设置」中更改。登录启动时程序驻留托盘。
- 手动应用含屏幕快照的布局可能切换主屏、分辨率、方向和屏幕位置。系统缩放比例由 Windows 管理。镜像显示请先切换为扩展模式。仅安装软件不会应用屏幕快照。
- 同时使用多个桌面整理工具可能发生冲突。切换前请自行退出另一个整理工具。如果格子或原图标未出现，检查托盘的「显示桌面格子」和 Windows 桌面「查看 → 显示桌面图标」。
- 布局保存在 `%LOCALAPPDATA%\DesktopLayoutOrganizer\layout.xml`，上一版备份为 `layout.xml.bak`。里面可能含个人文件路径，请勿直接上传到公开 Issue。
- 升级前先从托盘退出，再运行新版安装包。卸载时同样先退出，从 Windows 设置的「应用」中卸载。卸载保留布局和原文件。手动删除程序文件不会完成卸载。

## 从源码构建

在 64 位 Windows 上使用 PowerShell 7 和系统 .NET Framework 编译器。程序本体无需第三方运行库。

```powershell
pwsh -NoProfile -File .\build.ps1 -Verify
pwsh -NoProfile -File .\qa\check-desktop-layer.ps1
pwsh -NoProfile -File .\tests\check-desktop-zorder.ps1
```

程序输出到 `bin\DesktopLayoutOrganizer.exe`。打包另需 NSIS 3，当前发布使用 3.13。运行 `pwsh -NoProfile -File .\installer\build.ps1 -MakeNSIS "C:\Program Files (x86)\NSIS\makensis.exe"`，输出在 `bin\release`。只在没有安装本软件的测试账户里运行 `pwsh -NoProfile -File .\installer\test.ps1`，它会实际安装、覆盖安装、自检并卸载。更多验证见 [AGENTS.md](AGENTS.md)。

自行构建的文件哈希可能与发行版不同。发布新版本时需同步更新安装脚本中的版本与两项校验值。
