# Run in a disposable Windows account. Never replace an existing installation.
$ErrorActionPreference = 'Stop'
$out = Join-Path (Split-Path -Parent $PSScriptRoot) 'bin\release'
$target = Join-Path $env:LOCALAPPDATA 'Programs\DesktopLayoutOrganizer'
$exe = Join-Path $target 'DesktopLayoutOrganizer.exe'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DesktopLayoutOrganizer'
$link = Join-Path ([Environment]::GetFolderPath('Programs')) '多屏桌面整理器.lnk'
$layout = Join-Path $env:LOCALAPPDATA 'DesktopLayoutOrganizer\layout.xml'
function Read-LayoutDigest {
    if (Test-Path -LiteralPath $layout) { (Get-FileHash -LiteralPath $layout).Hash }
}
function Invoke-TestProcess([string]$path, [string[]]$options) {
    $process = Start-Process -FilePath $path -ArgumentList $options -WindowStyle Hidden -PassThru
    try {
        if (!$process.WaitForExit(30000) -or $process.ExitCode -ne 0) { throw "$path failed, exit code $($process.ExitCode)" }
    } finally { $process.Dispose() }
}
foreach ($p in $target,$link,$key) {
    if (Test-Path -LiteralPath $p) { throw "Already present, refusing to run test: $p" }
}
$before = Read-LayoutDigest
$hash = (Get-FileHash "$out\DesktopLayoutOrganizer.exe").Hash
$report = Join-Path $env:TEMP ("DesktopLayoutSmoke-" + [guid]::NewGuid().ToString('N') + '.txt')
try {
    foreach ($phase in 'install','reinstall') {
        Invoke-TestProcess "$out\DesktopLayoutOrganizer-Setup.exe" @('/S')
        if ((Get-FileHash -LiteralPath $exe).Hash -ne $hash) { throw 'Installed file mismatch' }
        if ((Get-ItemProperty -LiteralPath $key).InstallLocation -ne $target) { throw 'Registration mismatch' }
        if ((New-Object -ComObject WScript.Shell).CreateShortcut($link).TargetPath -ne $exe) { throw 'Start menu mismatch' }
        "PASS $phase"
    }
    Invoke-TestProcess $exe @('--smoke',('"' + $report + '"'))
    if ((Get-Content $report -Raw) -notmatch '^PASS UI ') { throw 'Smoke test failed' }
    'PASS installed UI'
} finally {
    if (Test-Path -LiteralPath $report) { Remove-Item -LiteralPath $report }
    if ((Test-Path -LiteralPath $exe) -and (Get-FileHash -LiteralPath $exe).Hash -eq $hash -and
        (Test-Path -LiteralPath "$target\Uninstall.exe")) {
        Start-Sleep -Milliseconds 800
        Start-Process -FilePath "$target\Uninstall.exe" -ArgumentList '/S' -WindowStyle Hidden -Wait
    }
}
# NSIS hands off to a temporary copy so it can remove its own executable.
$watch = [Diagnostics.Stopwatch]::StartNew()
foreach ($p in $target,$link,$key) {
    while ((Test-Path -LiteralPath $p) -and $watch.ElapsedMilliseconds -lt 10000) { Start-Sleep -Milliseconds 100 }
    if (Test-Path -LiteralPath $p) { throw "Uninstall left $p" }
}
if ((Read-LayoutDigest) -ne $before) { throw 'Layout changed' }
'PASS uninstall and layout preservation'
