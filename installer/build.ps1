param([string]$MakeNSIS = 'makensis.exe')
$ErrorActionPreference = 'Stop'
$version = '1.0.0'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'bin\release'
$stage = Join-Path $out 'build'
New-Item -ItemType Directory -Path $out -Force | Out-Null
if (Test-Path -LiteralPath $stage) { throw "上次构建未完成。请检查目录 $stage" }
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    foreach ($name in 'src','tests','build.ps1') {
        Copy-Item -LiteralPath (Join-Path $root $name) -Destination $stage -Recurse
    }
    & pwsh -NoProfile -File "$stage\build.ps1" -Verify
    if ($LASTEXITCODE) { throw '构建或测试失败' }
    Copy-Item -LiteralPath "$stage\bin\DesktopLayoutOrganizer.exe" -Destination $out -Force
    & $MakeNSIS /V2 "/DVERSION=$version" "/DOUT=$out" "$PSScriptRoot\Windows.nsi"
    if ($LASTEXITCODE) { throw 'NSIS 构建失败' }
    $lines = foreach ($name in 'DesktopLayoutOrganizer-Setup.exe','DesktopLayoutOrganizer.exe') {
        '{0}  {1}' -f (Get-FileHash -LiteralPath "$out\$name" -Algorithm SHA256).Hash.ToLowerInvariant(),$name
    }
    $lines | Set-Content -LiteralPath "$out\SHA256SUMS.txt" -Encoding ascii
    $lines
} finally {
    Remove-Item -LiteralPath $stage -Recurse -Force
}
