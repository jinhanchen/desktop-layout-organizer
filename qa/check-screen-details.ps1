$ErrorActionPreference = 'Stop'
$stage = Split-Path -Parent $PSScriptRoot
$output = New-Item -ItemType Directory -Force (Join-Path $stage 'bin/screen-details-qa')
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$src = Join-Path $stage 'src'
$sources = (Get-ChildItem -LiteralPath $src -Filter '*.cs' -File).FullName
$refs = '/reference:System.Drawing.dll','/reference:System.Windows.Forms.dll','/reference:System.Core.dll','/reference:Accessibility.dll','/reference:Microsoft.CSharp.dll'
$resource = '/resource:' + (Join-Path $src 'Mist.jpg') + ',DesktopOrganizer.Mist.jpg'
$manifest = '/win32manifest:' + (Join-Path $src 'Organizer.manifest')
$test = Join-Path $output.FullName 'ScreenDetailsChecks.exe'
$runner = Join-Path $output.FullName 'IsolatedRunner.exe'
& $compiler /nologo /warnaserror /target:winexe /main:ScreenDetailsChecks "/out:$test" $resource $manifest @refs @sources (Join-Path $PSScriptRoot 'ScreenDetailsChecks.cs')
if ($LASTEXITCODE) { throw 'Screen details checks did not compile.' }
& $compiler /nologo /warnaserror /target:exe "/out:$runner" (Join-Path $PSScriptRoot 'IsolatedRunner.cs')
if ($LASTEXITCODE) { throw 'Private desktop runner did not compile.' }
$label = [Guid]::NewGuid().ToString('N')
& $runner $test $label
$status = $LASTEXITCODE
$report = Join-Path $output.FullName ($label + '.txt')
if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Encoding UTF8 }
if ($status -or !(Test-Path -LiteralPath $report)) { throw "Screen details checks failed ($status)." }
