$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Keep JSON out of the game. Both game versions use the existing Def and DefInjected keys.
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
$source = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'UpdateNotices.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$defsPath = Join-Path $root 'Defs\Misc\UpdateNotices.xml'
$zhPath = Join-Path $root 'Languages\ChineseSimplified (简体中文)\DefInjected\MagicStorage.UpdateNoticeDef\UpdateNotices.xml'
$utf8 = [Text.UTF8Encoding]::new($false)

function Add-NoticeElement([Xml.XmlNode]$Parent, [string]$Name, [string]$Text) {
    $child = $Parent.OwnerDocument.CreateElement($Name)
    [void]$Parent.AppendChild($child)
    if ($PSBoundParameters.ContainsKey('Text')) { $child.InnerText = $Text }
    else { return $child }
}

function Add-NoticeTranslation([Xml.XmlNode]$Parent, $Name, $Key, $Pair, $Color = $null) {
    foreach ($language in 'en', 'zh') {
        $value = $Pair.$language
        if ($value -isnot [string] -or [string]::IsNullOrWhiteSpace($value)) {
            throw "Missing $language text for $Key"
        }
        if ($Color) { $value = "<color=$Color>$value</color>" }
        if ($language -eq 'en') { Add-NoticeElement $Parent $Name $value }
        else { Add-NoticeElement $zh.DocumentElement $Key $value }
    }
}

function ConvertTo-NoticeXml([Xml.XmlDocument]$Document) {
    $settings = [Xml.XmlWriterSettings]::new()
    $settings.Indent = $true
    $settings.Encoding = $utf8
    $stream = [IO.MemoryStream]::new()
    try {
        $writer = [Xml.XmlWriter]::Create($stream, $settings)
        try { $Document.Save($writer) } finally { $writer.Dispose() }
        return $utf8.GetString($stream.ToArray()) + [Environment]::NewLine
    } finally { $stream.Dispose() }
}

$defs = [xml]'<Defs />'
$zh = [xml]'<LanguageData />'
foreach ($document in $defs, $zh) {
    $comment = $document.CreateComment(' Generated from Source/MagicStorage/UpdateNotice/UpdateNotices.json. Edit the JSON only. ')
    [void]$document.DocumentElement.AppendChild($comment)
}

$versions = @{}
if ($source.releases -isnot [array] -or !$source.releases.Count) { throw 'No releases in UpdateNotices.json' }
foreach ($release in $source.releases) {
    $version = $release.version
    if ($version -notmatch '^[0-9]+(\.[0-9]+){1,3}$' -or $versions.ContainsKey($version)) {
        throw "Invalid or duplicate release version '$version'"
    }
    $versions[$version] = $true
    $id = 'MS_UpdateNotice_' + $version.Replace('.', '_')
    $def = Add-NoticeElement $defs.DocumentElement 'MagicStorage.UpdateNoticeDef'
    Add-NoticeElement $def 'defName' $id
    Add-NoticeTranslation $def 'label' "$id.label" $source.label
    Add-NoticeElement $def 'version' $version
    $sections = Add-NoticeElement $def 'sections'
    if ($release.sections -isnot [array] -or !$release.sections.Count) { throw "Missing sections for $version" }
    $i = 0
    foreach ($section in $release.sections) {
        $key = "$id.sections.$i"
        $category = $source.categories.PSObject.Properties[$section.category]
        if (!$category) { throw "Unknown category '$($section.category)' for $key" }
        $color = $category.Value.color
        if ($null -ne $color -and $color -notmatch '^#[0-9a-f]{6}$') { throw "Invalid color for $key" }
        $group = Add-NoticeElement $sections 'li'
        Add-NoticeTranslation $group 'heading' "$key.heading" $category.Value $color
        $entries = Add-NoticeElement $group 'entries'
        if ($section.entries -isnot [array] -or !$section.entries.Count) { throw "Missing entries for $key" }
        $j = 0
        foreach ($entry in $section.entries) {
            Add-NoticeTranslation $entries 'li' "$key.entries.$j" $entry
            $j++
        }
        $i++
    }
}

# Finish validation and serialization before replacing either language.
$outputs = [ordered]@{}
$outputs[$defsPath] = ConvertTo-NoticeXml $defs
$outputs[$zhPath] = ConvertTo-NoticeXml $zh
foreach ($path in $outputs.Keys) {
    if (![IO.File]::Exists($path) -or [IO.File]::ReadAllText($path) -cne $outputs[$path]) {
        [IO.File]::WriteAllText($path, $outputs[$path], $utf8)
        Write-Output "Generated $path"
    }
}
