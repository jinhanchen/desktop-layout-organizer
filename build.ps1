param([switch]$Verify)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw '.NET Framework 4.x 的 C# 编译器不存在。' }
$out = New-Item -Type Directory -Force (Join-Path $PSScriptRoot 'bin')
$sources = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' -File |
  Select-Object -ExpandProperty FullName)
$manifest = Join-Path $PSScriptRoot 'src\Organizer.manifest'
$icon = Join-Path $PSScriptRoot 'src\Organizer.ico'
$mist = '/resource:' + (Join-Path $PSScriptRoot 'src\Mist.jpg') + ',DesktopOrganizer.Mist.jpg'
$references = '/reference:System.Windows.Forms.dll', '/reference:System.Drawing.dll', '/reference:System.Core.dll', '/reference:Microsoft.CSharp.dll', '/reference:Accessibility.dll'
$app = Join-Path $out.FullName 'DesktopLayoutOrganizer.exe'
& $compiler /nologo /warnaserror /optimize+ /target:winexe /main:Program "/out:$app" "/win32manifest:$manifest" "/win32icon:$icon" $mist @references @sources
if ($LASTEXITCODE -ne 0) { throw '应用编译失败。' }
if ($Verify) {
  $test = Join-Path $out.FullName 'LayoutChecks.exe'
  $checks = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'tests') -Filter '*.cs' -File |
    Select-Object -ExpandProperty FullName)
  & $compiler /nologo /warnaserror /target:exe /main:LayoutChecks "/out:$test" $mist @references @sources @checks
  if ($LASTEXITCODE -ne 0) { throw '测试编译失败。' }
  & $test
  if ($LASTEXITCODE -ne 0) { throw '布局测试失败。' }
  $resultPath = Join-Path $out.FullName ('smoke-' + [guid]::NewGuid().ToString('N') + '.txt')
  try {
    $process = Start-Process -FilePath $app -ArgumentList @('--smoke', ('"' + $resultPath + '"')) -PassThru
    if (-not $process.WaitForExit(15000)) { Stop-Process -Id $process.Id; throw '窗口测试超时。' }
    if (-not (Test-Path -LiteralPath $resultPath)) { throw '缺少窗口测试结果。' }
    $smoke = Get-Content -LiteralPath $resultPath -Raw
    if ($process.ExitCode -ne 0 -or $smoke -notmatch '^PASS UI ') { throw $smoke }
    Write-Output $smoke
  } finally {
    if (Test-Path -LiteralPath $resultPath) { Remove-Item -LiteralPath $resultPath }
  }
}
Write-Output "已构建 $app"


