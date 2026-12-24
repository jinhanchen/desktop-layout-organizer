# 让 AI Agent 部署多屏桌面整理器

适用版本 **v1.0.0**，仓库 **[jinhanchen/desktop-layout-organizer](https://github.com/jinhanchen/desktop-layout-organizer)**。以下步骤安装已发布的软件。只需要安装时，请勿克隆仓库、编译源码或运行开发测试。

## 给使用者

将 [项目首页的安装指令](README.md#交给-ai-agent-安装) 发给有本机操作能力的 Agent。只提供文字回答的助手无法替你安装。也可以 [下载图形安装包](https://github.com/jinhanchen/desktop-layout-organizer/releases/download/v1.0.0/DesktopLayoutOrganizer-Setup.exe) 自己操作。

## 给执行安装的 Agent

1. 确认目标是用户正在使用的 64 位 Windows 10 / 11 账户，已安装 .NET Framework 4.8 或更高版本。不要使用 SYSTEM、管理员账户或远程沙箱来代替当前用户。
2. 获取 [最新正式版](https://github.com/jinhanchen/desktop-layout-organizer/releases/latest)。若版本不同，使用该版本标签下的部署说明、脚本和哈希，不能混用。存在新版时不要降级。若其他版本正在运行，请让用户通过托盘「退出」，不要强制结束进程。
3. 下载下表中同一版本的文件到新的临时目录。不要下载源代码 ZIP 作为安装包。请先阅读脚本，再使用本机允许的执行方式。不要直接执行网络返回的字符串。

| 文件 | 用途 |
| --- | --- |
| [DesktopLayoutOrganizer-Setup.exe](https://github.com/jinhanchen/desktop-layout-organizer/releases/download/v1.0.0/DesktopLayoutOrganizer-Setup.exe) | 当前用户安装包，支持大写 `/S` 静默参数 |
| [install.ps1](https://github.com/jinhanchen/desktop-layout-organizer/blob/v1.0.0/installer/install.ps1) | [下载脚本](https://github.com/jinhanchen/desktop-layout-organizer/releases/download/v1.0.0/install.ps1)，核对安装包、执行静默安装并验证结果。脚本本身不联网。 |
| [SHA256SUMS.txt](https://github.com/jinhanchen/desktop-layout-organizer/releases/download/v1.0.0/SHA256SUMS.txt) | 核对下载的文件和安装后的主程序。SHA-256 用于检查文件一致性，不能代替发布者签名。 |

### 校验与安装

在下载目录执行下列 PowerShell 命令。请将脚本与版本标签中的源文件对照检查。安装包未签名，如果系统策略或安全软件阻止操作，请停止并报告，不要解除限制。

```powershell
$ErrorActionPreference = 'Stop'
$expected = '7f171ac0271cc18fef39ad582a9cf7697713bf85f5498553aeef79ebce6d294a'
$setup = (Resolve-Path -LiteralPath '.\DesktopLayoutOrganizer-Setup.exe').Path
if ((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash -ne $expected) {
    throw '安装包不匹配，请停止安装'
}
& .\install.ps1 -InstallerPath $setup
```

脚本检查主程序哈希、开始菜单快捷方式目标、卸载程序和注册版本。重复执行会识别已经完整安装的同一版本。脚本不自动启动应用。若用户只允许图形安装，请改用安装向导。

### 验收和交付

- 确认输出 `Verified Desktop Layout Organizer 1.0.0`。安装目录为 `%LOCALAPPDATA%\Programs\DesktopLayoutOrganizer`，开始菜单项为「多屏桌面整理器」。应用注册在 `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\DesktopLayoutOrganizer`。
- 分别报告安装版本、校验结果、启动入口和是否已经启动。没有实际启动时不要声称完成了桌面交互验证。
- 用户要求启动时才从开始菜单打开。首次正常启动默认注册登录启动，提供桌面分组和隐藏重复图标功能。告知用户可在托盘设置中关闭。不要替用户启用预览桌面、切换显示器设置、拖动文件或覆盖现有布局。
- 静默安装遇到退出码 10 时检查操作系统，11 检查 .NET Framework，12 检查文件占用，13 检查同名文件或安装位置冲突，14 检查快捷方式和注册信息。其他非零退出码也应视为失败。不得删除冲突文件来强行安装。
- 仅在用户要求卸载时，先正常退出，再通过 Windows 设置卸载。自动化卸载可使用安装目录下的 `Uninstall.exe /S`，等待卸载进程及其子进程完成后再核对卸载入口。保留 `%LOCALAPPDATA%\DesktopLayoutOrganizer` 下的布局和备份。不要把用户配置、文件清单或桌面截图上传到 GitHub。
