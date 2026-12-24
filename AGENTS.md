# 验证
运行 `pwsh -NoProfile -File ./build.ps1 -Verify`。它编译 WinForms 应用并运行布局与持久化验证。
手动验收需在 Windows 真机插拔外屏。只在屏幕配置稳定后保存用户的主动布局操作。临时重排和拓扑进入过程中禁止回写配置。
分组保存的是原文件引用。任何分组操作都不得移动或删除引用的原文件。
解散格子、重启后找回未分类项目以及保存失败回滚，用 `pwsh -NoProfile -File ./tests/check-group-disband.ps1` 在隔离桌面验证。
管理面板交互用 `pwsh -NoProfile -File ./qa/measure.ps1 -Label verify -InteractionOnly -Synthetic` 验证。它只使用测试文件和隔离桌面。
打开管理面板、切页、恢复布局及 Explorer 重建后的窗口层级，用 `pwsh -NoProfile -File ./tests/check-desktop-zorder.ps1` 验证。测试在私有桌面检查窗口实际堆叠顺序。复查刷新桌面、Win+R、关闭资源管理器后格子消失时，同时检查格子可见状态和它们是否在 Explorer 桌面之上、普通应用之下。Win+R 必须从 Win+D 显示桌面后的状态再测，普通应用前台直接打开「运行」不会经过同样的桌面堆叠顺序。
手动切换布局后，用 `pwsh -NoProfile -File ./qa/check-layout-switch.ps1` 核验真实格子窗口坐标。管理面板跨屏字号与间距用 `pwsh -NoProfile -File ./qa/check-manager-dpi.ps1` 验证。
屏幕快照用 `pwsh -NoProfile -File ./qa/check-display-snapshot.ps1` 验证事务与回滚，`pwsh -NoProfile -File ./qa/check-screen-details.ps1` 验证明细。原生驱动检查用 `pwsh -NoProfile -File ./qa/check-win-display.ps1`，实机部分只读取和校验，整批应用使用模拟驱动。
性能回归用 `pwsh -NoProfile -File ./qa/measure.ps1 -Label perf -Synthetic` 测量管理面板，`pwsh -NoProfile -File ./qa/check-drag-paint.ps1` 核对格子绘制，`pwsh -NoProfile -File ./qa/check-search-launch.ps1` 覆盖搜索、应用启动和首帧图标加载。做耗时对照时请单独运行基准。
当前布局自动保存、临时编辑及重启恢复用 `pwsh -NoProfile -File ./qa/check-layout-autosave.ps1` 验证，设置页勾选和跨屏缩放用 `pwsh -NoProfile -File ./qa/check-autosave-settings-ui.ps1` 验证。两者都在私有桌面使用临时配置。
桌面刷新瞬间的图标可见性和框选用 `pwsh -NoProfile -File ./qa/check-icon-refresh.ps1` 在私有桌面复现。
图标清晰度用 `pwsh -NoProfile -File ./qa/check-icon-resolution.ps1` 验证。测试使用带不同颜色分辨率帧的临时快捷方式，同时检查透明度和快捷方式角标。
自研桌面窗口用 `pwsh -NoProfile -File ./qa/check-desktop-layer.ps1` 在隔离桌面验证图标避让、焦点、多选、右键菜单分流、F5 刷新重绘、DPI 和连续加载。空满切换使用模拟状态，无需改动真实回收站。
用 `pwsh -NoProfile -File ./qa/check-group-startup.ps1 -Runs 5` 在隔离桌面只读当前布局，分开测量格子首帧和首屏图标加载完成时间。对比前后版本时单独运行，加 `-ExpectedIcons 数量` 确保首屏图标数一致。
新增快捷方式要在 `pwsh -NoProfile -File ./qa/check-desktop-layer.ps1` 里同时测被格子遮挡和落入格子间隙的情况。Explorer 仍为已收纳项目保留坐标，验收时检查未分类列的下一格和点击目标。
登录启动用 `pwsh -NoProfile -File ./tests/check-desktop-zorder.ps1` 验证 Explorer 延迟出现、首次读取失败自动重试、格子显示前去重和托盘静默启动。只测格子首帧的脚本不会挂载桌面窗口。
