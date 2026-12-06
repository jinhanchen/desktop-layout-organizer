$ErrorActionPreference = 'Stop'
$stage = Split-Path -Parent $PSScriptRoot
$output = New-Item -ItemType Directory -Force (Join-Path $stage 'bin\layout-menu-qa')
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = (Get-ChildItem -LiteralPath (Join-Path $stage 'src') -Filter '*.cs' -File).FullName
$references = '/reference:System.Drawing.dll','/reference:System.Windows.Forms.dll','/reference:System.Core.dll','/reference:Accessibility.dll','/reference:Microsoft.CSharp.dll'
$resource = '/resource:' + (Join-Path $stage 'src\Mist.jpg') + ',DesktopOrganizer.Mist.jpg'
$test = Join-Path $output.FullName 'SavedLayoutMenuChecks.exe'
$runner = Join-Path $output.FullName 'IsolatedRunner.exe'
& $compiler /nologo /warnaserror /target:winexe /main:SavedLayoutMenuChecks "/out:$test" $resource @references @sources (Join-Path $PSScriptRoot 'SavedLayoutMenuChecks.cs') (Join-Path $PSScriptRoot 'LayoutCardChecks.cs')
if ($LASTEXITCODE) { throw 'Layout menu test compile failed.' }
& $compiler /nologo /warnaserror /target:exe "/out:$runner" (Join-Path $PSScriptRoot 'IsolatedRunner.cs')
if ($LASTEXITCODE) { throw 'Isolated runner compile failed.' }
$label = 'result-' + [guid]::NewGuid().ToString('N')
& $runner $test $label
$status = $LASTEXITCODE
$report = Join-Path $output.FullName ($label + '.txt')
if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Encoding UTF8 }
if ($status -or -not (Test-Path -LiteralPath $report)) { throw "Isolated layout menu checks failed ($status)." }
