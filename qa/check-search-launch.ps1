param([string]$SourceRoot, [switch]$Baseline)
$ErrorActionPreference = 'Stop'
if (!$SourceRoot) { $SourceRoot = Split-Path -Parent $PSScriptRoot }
$src = Join-Path $SourceRoot 'src'
$out = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ('OrganizerSearchQA-' + [guid]::NewGuid().ToString('N')))
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = (Get-ChildItem -LiteralPath $src -Filter '*.cs' -File).FullName
$refs = '/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/reference:System.Core.dll','/reference:Accessibility.dll','/reference:Microsoft.CSharp.dll'
$extra = if ($Baseline) { '/define:SEARCH_QA_BASELINE' } else { '/define:SEARCH_QA_CURRENT' }
$test = Join-Path $out.FullName 'SearchLaunchChecks.exe'
$runner = Join-Path $out.FullName 'IsolatedRunner.exe'
& $compiler /nologo /warnaserror /optimize+ /target:winexe /main:SearchLaunchChecks $extra "/out:$test" ("/win32manifest:" + (Join-Path $src 'Organizer.manifest')) @refs @sources (Join-Path $PSScriptRoot 'SearchLaunchChecks.cs')
if ($LASTEXITCODE) { throw 'Search and launch checks did not compile.' }
& $compiler /nologo /target:exe "/out:$runner" (Join-Path $PSScriptRoot 'IsolatedRunner.cs')
if ($LASTEXITCODE) { throw 'Private desktop runner did not compile.' }
if (!$Baseline) {
    & $compiler /nologo /target:winexe /main:LaunchMarker ("/out:" + (Join-Path $out.FullName 'LaunchMarker.exe')) (Join-Path $PSScriptRoot 'LaunchMarker.cs')
    if ($LASTEXITCODE) { throw 'Shell marker did not compile.' }
}
$report = Join-Path $out.FullName 'result.txt'
& $runner $test
$result = $LASTEXITCODE
if (Test-Path -LiteralPath $report) { Get-Content -Encoding UTF8 -LiteralPath $report }
if ($result -or !(Test-Path -LiteralPath $report)) { throw "Search and launch checks failed ($result)." }
Write-Output $report
