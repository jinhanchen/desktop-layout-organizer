$ErrorActionPreference = 'Stop'
$stage = Split-Path -Parent $PSScriptRoot
$out = New-Item -ItemType Directory -Force (Join-Path $stage 'bin/desktop-layer-qa')
$src = Join-Path $stage 'src'
$csc = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = (Get-ChildItem -LiteralPath $src -Filter '*.cs' -File).FullName
$refs = '/reference:System.Drawing.dll','/reference:System.Windows.Forms.dll','/reference:System.Core.dll','/reference:Accessibility.dll','/reference:Microsoft.CSharp.dll'
$test = Join-Path $out.FullName 'DesktopLayerChecks.exe'
$runner = Join-Path $out.FullName 'IsolatedRunner.exe'
& $csc /nologo /warnaserror /target:winexe /main:DesktopLayerChecks "/out:$test" /win32manifest:"$src/Organizer.manifest" @refs @sources (Join-Path $PSScriptRoot 'DesktopLayerChecks.cs')
if ($LASTEXITCODE) { throw 'Desktop layer checks did not compile.' }
& $csc /nologo /warnaserror /target:exe "/out:$runner" (Join-Path $PSScriptRoot 'IsolatedRunner.cs')
if ($LASTEXITCODE) { throw 'Private desktop runner did not compile.' }
$label = [Guid]::NewGuid().ToString('N')
& $runner $test $label
$status = $LASTEXITCODE
$report = Join-Path $out.FullName ($label + '.txt')
if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Encoding UTF8 }
if ($status -or !(Test-Path -LiteralPath $report)) { throw "Desktop layer checks failed ($status)." }
