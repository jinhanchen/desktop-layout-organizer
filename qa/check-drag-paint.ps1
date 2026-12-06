param([string]$SourceRoot = (Split-Path -Parent $PSScriptRoot), [switch]$MeasureOnly)
$ErrorActionPreference = 'Stop'
$stage = Split-Path -Parent $PSScriptRoot
$out = Join-Path (Join-Path $stage 'bin\drag-paint-qa') ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$folder = Join-Path $SourceRoot 'src'
$sources = (Get-ChildItem -LiteralPath $folder -Filter '*.cs' -File | Where-Object Name -ne 'GroupWindow.cs').FullName
# Count actual PaintPanel calls on both versions without adding counters to the shipped executable.
$code = [IO.File]::ReadAllText((Join-Path $folder 'GroupWindow.cs'))
$entry = [regex]'private void PaintPanel\(Graphics graphics, bool translucent\)\s*\{'
if ($entry.Matches($code).Count -ne 1) { throw 'The group paint entry point has changed.' }
$instrumented = Join-Path $out 'GroupWindow.cs'
$probe = @'
private void PaintPanel(Graphics graphics, bool translucent)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try { PaintPanelForMeasurement(graphics, translucent); }
        finally { DragPaintChecks.RecordPaint(this, started); }
    }

    private void PaintPanelForMeasurement(Graphics graphics, bool translucent)
    {
'@
[IO.File]::WriteAllText($instrumented, $entry.Replace($code, $probe, 1))
$app = Join-Path $out 'DragPaintChecks.exe'
$runner = Join-Path $out 'IsolatedRunner.exe'
$refs = '/reference:System.Drawing.dll','/reference:System.Core.dll','/reference:System.Windows.Forms.dll','/reference:Accessibility.dll','/reference:Microsoft.CSharp.dll'
$resource = '/resource:' + (Join-Path $folder 'Mist.jpg') + ',DesktopOrganizer.Mist.jpg'
$manifest = '/win32manifest:' + (Join-Path $folder 'Organizer.manifest')
& $compiler /nologo /warnaserror /optimize+ /target:winexe /main:DragPaintChecks "/out:$app" $manifest $resource @refs @sources $instrumented (Join-Path $PSScriptRoot 'DragPaintChecks.cs')
if ($LASTEXITCODE) { throw 'Drag benchmark compilation failed.' }
& $compiler /nologo /warnaserror /target:exe "/out:$runner" (Join-Path $PSScriptRoot 'IsolatedRunner.cs')
if ($LASTEXITCODE) { throw 'Private desktop runner compilation failed.' }
$mode = if ($MeasureOnly) { 'measure' } else { 'verify' }
& $runner $app $mode
$status = $LASTEXITCODE
$report = Join-Path $out 'report.txt'
if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Encoding utf8 }
if ($status -or !(Test-Path -LiteralPath $report)) { throw "Drag paint checks failed ($status)." }
