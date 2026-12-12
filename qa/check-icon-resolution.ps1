param([string]$SourceRoot = (Split-Path -Parent $PSScriptRoot))
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path (Join-Path $root 'bin\icon-resolution-qa') ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$src = Join-Path $SourceRoot 'src'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = (Get-ChildItem -LiteralPath $src -File -Filter '*.cs').FullName
$refs = '/reference:System.Drawing.dll','/reference:System.Windows.Forms.dll','/reference:System.Core.dll',
    '/reference:Accessibility.dll','/reference:Microsoft.CSharp.dll'
$exe = Join-Path $out 'IconResolutionChecks.exe'
$runner = Join-Path $out 'IsolatedRunner.exe'
$manifest = '/win32manifest:' + (Join-Path $src 'Organizer.manifest')
& $compiler /nologo /warnaserror /target:winexe /main:IconResolutionChecks "/out:$exe" $manifest @refs @sources (Join-Path $PSScriptRoot 'IconResolutionChecks.cs')
if ($LASTEXITCODE) { throw 'Icon resolution checks did not compile.' }
& $compiler /nologo /warnaserror /target:exe "/out:$runner" (Join-Path $PSScriptRoot 'IsolatedRunner.cs')
if ($LASTEXITCODE) { throw 'Private desktop runner did not compile.' }
& $runner $exe
$status = $LASTEXITCODE
$report = Join-Path $out 'result.txt'
if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Encoding UTF8 }
if ($status -or !(Test-Path -LiteralPath $report)) { throw "Icon resolution checks failed ($status)." }
