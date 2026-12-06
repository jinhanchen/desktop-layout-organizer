param([string]$Label='candidate',[string]$SourceRoot,[switch]$Interaction,[switch]$InteractionOnly,[switch]$Synthetic)
$ErrorActionPreference='Stop'
$stage=Split-Path -Parent $PSScriptRoot
$src=if($SourceRoot){Join-Path $SourceRoot 'src'}else{Join-Path $stage 'src'}
$results=Join-Path $PSScriptRoot $Label
New-Item -ItemType Directory -Force -Path $results | Out-Null
$compiler=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe=Join-Path $results 'FrameQa.exe'
$sources=(Get-ChildItem -LiteralPath $src -Filter '*.cs' -File).FullName
$qa=(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File).FullName
$refs='/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/reference:System.Core.dll','/reference:Accessibility.dll','/reference:Microsoft.CSharp.dll'
$resource='/resource:'+(Join-Path $src 'Mist.jpg')+',DesktopOrganizer.Mist.jpg'
& $compiler /nologo /warnaserror /optimize+ /target:winexe /main:FrameQa "/out:$exe" ("/win32manifest:"+(Join-Path $src Organizer.manifest)) ("/win32icon:"+(Join-Path $src Organizer.ico)) $resource @refs @sources @qa
if($LASTEXITCODE){throw 'Compile failed'}
if($Interaction -or $InteractionOnly){
  $markerExe=Join-Path $results 'LaunchMarker.exe'
  & $compiler /nologo /target:winexe /main:LaunchMarker "/out:$markerExe" (Join-Path $PSScriptRoot 'LaunchMarker.cs')
  if($LASTEXITCODE){throw 'Marker compile failed'}
}
$runner=Join-Path $results IsolatedRunner.exe
& $compiler /nologo /target:exe /main:IsolatedRunner "/out:$runner" (Join-Path $PSScriptRoot 'IsolatedRunner.cs')
if($LASTEXITCODE){throw 'Isolated runner compile failed'}
$arguments=@('"'+$exe+'"')
if($InteractionOnly){$arguments+='interaction-only'}elseif($Interaction){$arguments+='interaction'}
if($Synthetic){$env:DESKTOP_ORGANIZER_QA_FIXTURE='synthetic'}
$p=Start-Process -FilePath $runner -ArgumentList $arguments -WindowStyle Hidden -PassThru
if(-not $p.WaitForExit(120000)){$p.Kill();throw 'Benchmark timeout'}
Get-Content -LiteralPath (Join-Path $results 'benchmark.txt')
if($p.ExitCode){exit 1}
