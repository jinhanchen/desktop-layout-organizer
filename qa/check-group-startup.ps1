param([string]$SourceRoot = (Split-Path -Parent $PSScriptRoot), [ValidateRange(1,20)][int]$Runs = 3,
    [int]$ExpectedIcons = -1, [string]$ExpectedArt = '')
$ErrorActionPreference = 'Stop'
$src = Join-Path $SourceRoot 'src'
$out = New-Item -Type Directory -Path (Join-Path $env:TEMP ('GridStart-' + [guid]::NewGuid().ToString('N')))
$csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$test = Join-Path $out 'GroupStartupChecks.exe'
$runner = Join-Path $out 'IsolatedRunner.exe'
$files = (Get-ChildItem -LiteralPath $src -Filter '*.cs').FullName
$refs = '/r:System.Drawing.dll','/r:System.Core.dll','/r:System.Windows.Forms.dll','/r:Microsoft.CSharp.dll','/r:Accessibility.dll'
& $csc /nologo /warnaserror /optimize+ /target:winexe /main:GroupStartupChecks "/out:$test" "/win32manifest:$src/Organizer.manifest" "/win32icon:$src/Organizer.ico" @refs @files (Join-Path $PSScriptRoot 'GroupStartupChecks.cs')
if ($LASTEXITCODE) { throw 'Startup check compilation failed.' }
& $csc /nologo /target:exe "/out:$runner" (Join-Path $PSScriptRoot 'IsolatedRunner.cs')
if ($LASTEXITCODE) { throw 'Desktop runner compilation failed.' }
$groups = @()
$loaded = @()
Write-Output "Reports: $($out.FullName)"
foreach ($i in 1..$Runs) {
    & $runner $test $i
    $result = Get-Content -LiteralPath (Join-Path $out "$i.txt") -Raw -Encoding UTF8
    $result
    if ($LASTEXITCODE -or $result -notmatch 'PASS .*groups=(\d+).*loaded=(\d+).* icons=(\d+)') { throw 'Startup check failed.' }
    if ($ExpectedIcons -ge 0 -and [int]$Matches[3] -ne $ExpectedIcons) { throw "Expected $ExpectedIcons icons." }
    $groups += [int]$Matches[1]
    $loaded += [int]$Matches[2]
    if ($ExpectedArt -and $result -notmatch ("art=" + [regex]::Escape($ExpectedArt) + '\b')) {
        throw 'Icon rendering differs from the reference run.'
    }
}
function Get-MedianMilliseconds($values) {
    $sorted = @($values | Sort-Object)
    $mid = [int][math]::Floor($values.Count / 2)
    if ($values.Count % 2) { return $sorted[$mid] }
    return ($sorted[$mid-1] + $sorted[$mid]) / 2
}
"Median ms: groups=$(Get-MedianMilliseconds $groups) icons=$(Get-MedianMilliseconds $loaded)"
