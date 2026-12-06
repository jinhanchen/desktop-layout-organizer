param([string]$Source = (Join-Path (Split-Path -Parent $PSScriptRoot) 'src'), [string]$Label = 'result')
$ErrorActionPreference = 'Stop'
$out = New-Item -ItemType Directory -Force (Join-Path (Split-Path -Parent $PSScriptRoot) "bin/manager-dpi-$Label")
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$files = (Get-ChildItem -LiteralPath $Source -Filter '*.cs' -File).FullName
$refs = '/reference:System.Drawing.dll','/reference:System.Windows.Forms.dll','/reference:System.Core.dll','/reference:Accessibility.dll','/reference:Microsoft.CSharp.dll'
$resource = '/resource:' + (Join-Path $Source 'Mist.jpg') + ',DesktopOrganizer.Mist.jpg'
$test = Join-Path $out.FullName 'ManagerDpiChecks.exe'
$runner = Join-Path $out.FullName 'IsolatedRunner.exe'
& $compiler /nologo /warnaserror /target:winexe /main:ManagerDpiChecks "/out:$test" "/win32manifest:$(Join-Path $Source 'Organizer.manifest')" $resource @refs @files (Join-Path $PSScriptRoot 'ManagerDpiChecks.cs')
if ($LASTEXITCODE) { throw 'Could not compile DPI checks.' }
& $compiler /nologo /warnaserror /target:exe "/out:$runner" (Join-Path $PSScriptRoot 'IsolatedRunner.cs')
if ($LASTEXITCODE) { throw 'Could not compile private desktop runner.' }
$run = [Guid]::NewGuid().ToString('N')
& $runner $test $run
$status = $LASTEXITCODE
$report = Join-Path $out.FullName ($run + '.txt')
if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Encoding UTF8 }
if ($status -or !(Test-Path -LiteralPath $report)) { throw "DPI checks failed ($status)." }
