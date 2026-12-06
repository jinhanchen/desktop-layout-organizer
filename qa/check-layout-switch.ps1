param([string]$SourceRoot = (Split-Path -Parent $PSScriptRoot), [string]$GeometrySource)
$ErrorActionPreference = 'Stop'
$stage = Split-Path -Parent $PSScriptRoot
$out = New-Item -ItemType Directory -Force (Join-Path $stage 'bin\layout-switch-qa')
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = (Get-ChildItem -LiteralPath (Join-Path $SourceRoot 'src') -Filter '*.cs' -File).FullName
$refs = '/reference:System.Drawing.dll','/reference:System.Windows.Forms.dll','/reference:System.Core.dll','/reference:Accessibility.dll','/reference:Microsoft.CSharp.dll'
$resource = '/resource:' + (Join-Path $SourceRoot 'src\Mist.jpg') + ',DesktopOrganizer.Mist.jpg'
$manifest = '/win32manifest:' + (Join-Path $SourceRoot 'src\Organizer.manifest')
$test = Join-Path $out 'LayoutSwitchChecks.exe'
$runner = Join-Path $out 'IsolatedRunner.exe'
& $compiler /nologo /warnaserror /target:winexe /main:LayoutSwitchChecks "/out:$test" $manifest $resource @refs @sources (Join-Path $PSScriptRoot 'LayoutSwitchChecks.cs')
if ($LASTEXITCODE) { throw 'Could not compile layout switch checks.' }
& $compiler /nologo /warnaserror /target:exe "/out:$runner" (Join-Path $PSScriptRoot 'IsolatedRunner.cs')
if ($LASTEXITCODE) { throw 'Could not compile private desktop runner.' }
$label = 'switch-' + [guid]::NewGuid().ToString('N')
if ($GeometrySource) {
    # Build a new XML file from an allowlist. Group names, paths and other user settings never enter the fixture.
    $inputXml = New-Object System.Xml.XmlDocument
    $inputXml.XmlResolver = $null
    $inputXml.Load((Resolve-Path -LiteralPath $GeometrySource).Path)
    $layouts = @($inputXml.SelectNodes('/OrganizerData/NamedLayouts/NamedLayout') | Select-Object -First 2)
    if ($layouts.Count -ne 2) { throw 'The optional comparison requires two saved layouts.' }
    $ids = @{}
    $writer = [System.Xml.XmlWriter]::Create((Join-Path $out ($label + '.geometry.xml')))
    try {
        $writer.WriteStartElement('OrganizerData')
        $writer.WriteStartElement('Groups')
        foreach ($group in $inputXml.SelectNodes('/OrganizerData/Groups/Group')) {
            $key = $group.SelectSingleNode('Id').InnerText
            $ids[$key] = 'group-' + ($ids.Count + 1)
            $writer.WriteStartElement('Group')
            $writer.WriteElementString('Id', $ids[$key])
            if ($group.SelectSingleNode('Compact')) { $writer.WriteElementString('Compact', $group.Compact) }
            $writer.WriteEndElement()
        }
        $writer.WriteEndElement()
        $writer.WriteStartElement('NamedLayouts')
        for ($index = 0; $index -lt $layouts.Length; $index++) {
            $layout = $layouts[$index]
            $writer.WriteStartElement('NamedLayout')
            $writer.WriteElementString('Name', ('Geometry ' + $index))
            if ($layout.SelectSingleNode('Page')) { $writer.WriteElementString('Page', $layout.Page) }
            $writer.WriteStartElement('Positions')
            foreach ($pos in $layout.SelectNodes('Positions/Position')) {
                $key = $pos.SelectSingleNode('GroupId').InnerText
                if (-not $ids.ContainsKey($key)) { continue }
                $writer.WriteStartElement('Position')
                $writer.WriteElementString('GroupId', $ids[$key])
                foreach ($field in 'MonitorId','X','Y','Width','Height','Page','Icon','Collapsed') {
                    $node = $pos.SelectSingleNode($field)
                    if ($node) { $writer.WriteElementString($field, $node.InnerText) }
                }
                $writer.WriteEndElement()
            }
            $writer.WriteEndElement()
            $writer.WriteEndElement()
        }
        $writer.WriteEndElement()
        $writer.WriteEndElement()
    } finally { $writer.Dispose() }
}
& $runner $test $label
$status = $LASTEXITCODE
$report = Join-Path $out ($label + '.txt')
if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Encoding UTF8 }
if ($status -or -not (Test-Path -LiteralPath $report)) { throw "Layout switch checks failed ($status)." }
