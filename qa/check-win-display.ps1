$ErrorActionPreference = 'Stop'
$stage = Split-Path -Parent $PSScriptRoot
$out = New-Item -ItemType Directory -Force (Join-Path $stage 'bin\win-display-qa')
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = 'WindowsDisplayConfig','Platform','Layout','ScreenSnapshots','Appearance','LayerSurface','GroupGlyphs','ItemHover' | ForEach-Object {
    Join-Path $stage ('src\' + $_ + '.cs')
}
$refs = '/reference:System.Drawing.dll','/reference:System.Core.dll','/reference:System.Windows.Forms.dll','/reference:Microsoft.CSharp.dll','/reference:Accessibility.dll'
$manifest = '/win32manifest:' + (Join-Path $stage 'src\Organizer.manifest')
$test = Join-Path $out.FullName 'WinDisplayChecks.exe'
& $compiler /nologo /warnaserror /target:exe /main:WinDisplayChecks "/out:$test" $manifest @refs @sources (Join-Path $PSScriptRoot 'WinDisplayChecks.cs')
if ($LASTEXITCODE) { throw 'Could not compile Windows display checks.' }
& $test
if ($LASTEXITCODE) { throw 'Windows display checks failed.' }
