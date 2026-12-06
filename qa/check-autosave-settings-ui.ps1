$ErrorActionPreference = 'Stop'
$stage = Split-Path -Parent $PSScriptRoot
$out = New-Item -ItemType Directory -Force (Join-Path $stage 'bin/autosave-settings-ui-qa')
$src = Join-Path $stage 'src'
$csc = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = (Get-ChildItem -LiteralPath $src -Filter '*.cs' -File).FullName
$refs = '/reference:System.Drawing.dll','/reference:System.Windows.Forms.dll','/reference:System.Core.dll','/reference:Accessibility.dll','/reference:Microsoft.CSharp.dll'
$test = Join-Path $out.FullName 'AutoSaveSettingsUiChecks.exe'
$runner = Join-Path $out.FullName 'IsolatedRunner.exe'
$resource = '/resource:' + (Join-Path $src 'Mist.jpg') + ',DesktopOrganizer.Mist.jpg'
$manifest = '/win32manifest:' + (Join-Path $src 'Organizer.manifest')
& $csc /nologo /warnaserror /target:winexe /main:AutoSaveSettingsUiChecks "/out:$test" $manifest $resource @refs @sources (Join-Path $PSScriptRoot 'AutoSaveSettingsUiChecks.cs')
if ($LASTEXITCODE) { throw 'Auto-save settings UI checks did not compile.' }
& $csc /nologo /warnaserror /target:exe "/out:$runner" (Join-Path $PSScriptRoot 'IsolatedRunner.cs')
if ($LASTEXITCODE) { throw 'Private desktop runner did not compile.' }
$label = [Guid]::NewGuid().ToString('N')
& $runner $test $label
$status = $LASTEXITCODE
$report = Join-Path $out.FullName ($label + '.txt')
if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Encoding UTF8 }
if ($status -or !(Test-Path -LiteralPath $report)) { throw "Auto-save settings UI checks failed ($status)." }
