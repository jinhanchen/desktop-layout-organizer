# 验证
运行 `pwsh -NoProfile -File ./build.ps1 -Verify`。它编译 WinForms 应用并运行布局与持久化验证。
手动验收需在 Windows 真机插拔外屏。只在屏幕配置稳定后保存用户的主动布局操作。临时重排和拓扑进入过程中禁止回写配置。
分组保存的是原文件引用。任何分组操作都不得移动或删除引用的原文件。
解散格子、重启后找回未分类项目以及保存失败回滚，用 `pwsh -NoProfile -File ./tests/check-group-disband.ps1` 在隔离桌面验证。
管理面板交互用 `pwsh -NoProfile -File ./qa/measure.ps1 -Label verify -InteractionOnly -Synthetic` 验证。它只使用测试文件和隔离桌面。
打开管理面板、切页、恢复布局及 Explorer 重建后的窗口层级，用 `pwsh -NoProfile -File ./tests/check-desktop-zorder.ps1` 验证。测试在私有桌面检查窗口实际堆叠顺序。
手动切换布局后，用 `pwsh -NoProfile -File ./qa/check-layout-switch.ps1` 核验真实格子窗口坐标。管理面板跨屏字号与间距用 `pwsh -NoProfile -File ./qa/check-manager-dpi.ps1` 验证。
屏幕快照用 `pwsh -NoProfile -File ./qa/check-display-snapshot.ps1` 验证事务与回滚，`pwsh -NoProfile -File ./qa/check-screen-details.ps1` 验证明细。原生驱动检查用 `pwsh -NoProfile -File ./qa/check-win-display.ps1`，实机部分只读取和校验，整批应用使用模拟驱动。
性能回归用 `pwsh -NoProfile -File ./qa/measure.ps1 -Label perf -Synthetic` 测量管理面板，`pwsh -NoProfile -File ./qa/check-drag-paint.ps1` 核对格子绘制，`pwsh -NoProfile -File ./qa/check-search-launch.ps1` 覆盖搜索、应用启动和首帧图标加载。做耗时对照时请单独运行基准。
当前布局自动保存、临时编辑及重启恢复用 `pwsh -NoProfile -File ./qa/check-layout-autosave.ps1` 验证，设置页勾选和跨屏缩放用 `pwsh -NoProfile -File ./qa/check-autosave-settings-ui.ps1` 验证。两者都在私有桌面使用临时配置。
桌面刷新瞬间的图标可见性和框选用 `pwsh -NoProfile -File ./qa/check-icon-refresh.ps1` 在私有桌面复现。
