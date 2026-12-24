Unicode true
ManifestDPIAware true
RequestExecutionLevel user
SetCompressor /SOLID lzma
!include "MUI2.nsh"
!include "x64.nsh"
!include "WinVer.nsh"
!define PRODUCT "多屏桌面整理器"
!define APP "DesktopLayoutOrganizer.exe"
!define DEST "$LOCALAPPDATA\Programs\DesktopLayoutOrganizer"
!define UNKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\DesktopLayoutOrganizer"
!define LINK "$SMPROGRAMS\${PRODUCT}.lnk"
Name "${PRODUCT}"
OutFile "${OUT}\DesktopLayoutOrganizer-Setup.exe"
InstallDir "${DEST}"
Icon "..\src\Organizer.ico"
UninstallIcon "..\src\Organizer.ico"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "FileDescription" "${PRODUCT} 安装程序"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductName" "${PRODUCT}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "jinhanchen"
BrandingText "Desktop Layout Organizer  ${VERSION}"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TEXT "按屏幕配置记住格子的位置和大小。$\r$\n$\r$\n将为当前用户安装到 ${DEST}，并添加开始菜单快捷方式。$\r$\n$\r$\n升级前请先从托盘退出旧版。已保存的布局和分组会保留。"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP}"
!insertmacro MUI_PAGE_FINISH
!define MUI_UNCONFIRMPAGE_TEXT_TOP "将删除程序和开始菜单快捷方式。保留格子中的原文件、快捷方式和布局配置。请先从托盘退出程序。"
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH
!insertmacro MUI_LANGUAGE "SimpChinese"

Function .onInit
  SetRegView 64
  ${IfNot} ${RunningX64}
  ${OrIfNot} ${AtLeastWin10}
    MessageBox MB_ICONSTOP "需要 64 位 Windows 10 或 11。" /SD IDOK
    SetErrorLevel 10
    Abort
  ${EndIf}
  ReadRegDWORD $0 HKLM "Software\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
  ${If} $0 < 528040
    MessageBox MB_ICONSTOP "请先安装 .NET Framework 4.8 或更新版本。" /SD IDOK
    SetErrorLevel 11
    Abort
  ${EndIf}
FunctionEnd

!macro CheckClosed
  IfFileExists "$INSTDIR\${APP}" 0 ready
  retry:
    ClearErrors
    FileOpen $0 "$INSTDIR\${APP}" a
    IfErrors busy
    FileClose $0
    Goto ready
  busy:
    MessageBox MB_ICONEXCLAMATION|MB_RETRYCANCEL "程序正在运行或文件被占用。请从托盘退出多屏桌面整理器后重试。" /SD IDCANCEL IDRETRY retry
    SetErrorLevel 12
    Abort
  ready:
!macroend

Section "安装"
  SetShellVarContext current
  StrCpy $INSTDIR "${DEST}"
  ReadRegStr $1 HKCU "${UNKEY}" "InstallLocation"
  ${If} $1 != "$INSTDIR"
    IfFileExists "$INSTDIR\${APP}" conflict
    IfFileExists "$INSTDIR\Uninstall.exe" conflict
    IfFileExists "${LINK}" conflict
    Goto available
    conflict:
      MessageBox MB_ICONSTOP "目标位置或开始菜单有同名文件。请先检查已有版本。" /SD IDOK
      SetErrorLevel 13
      Abort
    available:
  ${EndIf}
  !insertmacro CheckClosed
  SetOutPath "$INSTDIR"
  File "${OUT}\${APP}"
  ClearErrors
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "${LINK}" "$INSTDIR\${APP}"
  WriteRegStr HKCU "${UNKEY}" "DisplayName" "${PRODUCT}"
  WriteRegStr HKCU "${UNKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNKEY}" "DisplayIcon" "$INSTDIR\${APP}"
  WriteRegStr HKCU "${UNKEY}" "Publisher" "jinhanchen"
  WriteRegStr HKCU "${UNKEY}" "URLInfoAbout" "https://github.com/jinhanchen/desktop-layout-organizer"
  WriteRegStr HKCU "${UNKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNKEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNKEY}" "NoRepair" 1
  IfErrors 0 +3
    SetErrorLevel 14
    Abort
SectionEnd

Section "Uninstall"
  SetRegView 64
  SetShellVarContext current
  ReadRegStr $1 HKCU "${UNKEY}" "InstallLocation"
  ${If} $INSTDIR != "${DEST}"
  ${OrIf} $1 != "$INSTDIR"
    SetErrorLevel 13
    Abort
  ${EndIf}
  !insertmacro CheckClosed
  ClearErrors
  Delete "$INSTDIR\${APP}"
  IfErrors 0 +3
    SetErrorLevel 12
    Abort
  ReadRegStr $0 HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "DesktopLayoutOrganizer"
  ${If} $0 == '"$INSTDIR\${APP}" --startup'
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "DesktopLayoutOrganizer"
  ${EndIf}
  Delete "${LINK}"
  DeleteRegKey HKCU "${UNKEY}"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
