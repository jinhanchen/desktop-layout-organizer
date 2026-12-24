# Offline, current-user installation of the pinned Windows release. No network requests.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$InstallerPath)
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT -or ![Environment]::Is64BitOperatingSystem) {
    throw '需要 64 位 Windows 10 或 11。'
}
$version = '1.0.0'
$setupHash = '7f171ac0271cc18fef39ad582a9cf7697713bf85f5498553aeef79ebce6d294a'
$appHash = '846d56833f4cf06399127791605b5eb1f503406de3f9619259ae69d655a4da0f'
$exe = Join-Path $env:LOCALAPPDATA 'Programs\DesktopLayoutOrganizer\DesktopLayoutOrganizer.exe'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DesktopLayoutOrganizer'
$link = Join-Path ([Environment]::GetFolderPath('Programs')) '多屏桌面整理器.lnk'
function Test-Installation {
    (Test-Path -LiteralPath $exe -PathType Leaf) -and
        (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -eq $appHash -and
        (Test-Path -LiteralPath $key) -and (Get-ItemProperty -LiteralPath $key).DisplayVersion -eq $version -and
        (Test-Path -LiteralPath $link) -and (New-Object -ComObject WScript.Shell).CreateShortcut($link).TargetPath -eq $exe -and
        (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $exe) 'Uninstall.exe'))
}
$setup = (Resolve-Path -LiteralPath $InstallerPath).ProviderPath
if ([IO.Path]::GetExtension($setup) -ne '.exe' -or (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash -ne $setupHash) {
    throw '安装包校验失败，未执行。'
}
if (!(Test-Installation)) {
    if (Get-Process DesktopLayoutOrganizer -ErrorAction SilentlyContinue) { throw '请先在托盘退出正在运行的多屏桌面整理器。' }
    if ((Test-Path -LiteralPath $key) -and [version](Get-ItemProperty -LiteralPath $key).DisplayVersion -gt [version]$version) {
        throw '已安装更新版本，停止降级。'
    }
    $proc = Start-Process -FilePath $setup -ArgumentList '/S' -PassThru -Wait -WindowStyle Hidden
    if ($proc.ExitCode -ne 0) { throw "安装失败，退出码 $($proc.ExitCode)" }
    if (!(Test-Installation)) { throw '安装结果校验失败。' }
}
"Verified Desktop Layout Organizer $version at $exe"
