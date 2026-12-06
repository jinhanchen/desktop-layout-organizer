$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$run = Join-Path (Join-Path $root 'bin\display-snapshot-qa') ([Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run -Force | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$app = Join-Path $run 'DisplaySnapshotChecks.exe'
$runner = Join-Path $run 'IsolatedRunner.exe'
$sources = (Get-ChildItem -LiteralPath (Join-Path $root 'src') -File -Filter '*.cs').FullName
$refs = '/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/reference:System.Core.dll',
    '/reference:Accessibility.dll','/reference:Microsoft.CSharp.dll'
$resource = '/resource:' + (Join-Path $root 'src\Mist.jpg') + ',DesktopOrganizer.Mist.jpg'
$manifest = '/win32manifest:' + (Join-Path $root 'src\Organizer.manifest')
& $compiler /nologo /warnaserror /target:winexe /main:DisplaySnapshotChecks "/out:$app" $manifest $resource @refs @sources (Join-Path $PSScriptRoot 'DisplaySnapshotChecks.cs')
if ($LASTEXITCODE) { throw 'Display snapshot test compilation failed.' }
& $compiler /nologo /warnaserror /target:exe /main:IsolatedRunner "/out:$runner" (Join-Path $PSScriptRoot 'IsolatedRunner.cs')
if ($LASTEXITCODE) { throw 'Private desktop runner compilation failed.' }
& $runner $app
$exitCode = $LASTEXITCODE
$report = Join-Path $run 'result.txt'
if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Encoding utf8 }
if ($exitCode -or !(Test-Path -LiteralPath $report)) { throw "Display snapshot checks failed ($exitCode)." }
