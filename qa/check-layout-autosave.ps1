param([string]$SourceRoot = (Split-Path -Parent $PSScriptRoot))
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$run = Join-Path (Join-Path $root 'bin\layout-autosave-qa') ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run -Force | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$app = Join-Path $run 'LayoutAutoSaveChecks.exe'
$runner = Join-Path $run 'IsolatedRunner.exe'
$sources = (Get-ChildItem -LiteralPath (Join-Path $SourceRoot 'src') -File -Filter '*.cs').FullName
$refs = '/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/reference:System.Core.dll',
    '/reference:Accessibility.dll','/reference:Microsoft.CSharp.dll'
$resource = '/resource:' + (Join-Path $SourceRoot 'src\Mist.jpg') + ',DesktopOrganizer.Mist.jpg'
$manifest = '/win32manifest:' + (Join-Path $SourceRoot 'src\Organizer.manifest')
& $compiler /nologo /warnaserror /target:winexe /main:LayoutAutoSaveChecks "/out:$app" $manifest $resource @refs @sources (Join-Path $PSScriptRoot 'LayoutAutoSaveChecks.cs')
if ($LASTEXITCODE) { throw 'Layout auto-save check compilation failed.' }
& $compiler /nologo /warnaserror /target:exe "/out:$runner" (Join-Path $PSScriptRoot 'IsolatedRunner.cs')
if ($LASTEXITCODE) { throw 'Private desktop runner compilation failed.' }
& $runner $app
$status = $LASTEXITCODE
$report = Join-Path $run 'result.txt'
if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Encoding utf8 }
if ($status -or !(Test-Path -LiteralPath $report)) { throw "Layout auto-save checks failed ($status)." }
