#Requires -Version 7.0
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$workspace = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$pages = @(Get-ChildItem -LiteralPath (Join-Path $workspace 'assets/vsslssmod/config/handbook') -Filter '*.json' | Sort-Object Name | ForEach-Object {
    Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json
})
if ($pages.Count -lt 23 -or 'vsslssmod:wildlife' -cnotin $pages.pageCode) { throw 'Missing handbook chapters.' }
$externalPages = @('flocks-birds', 'butcheringguide', 'butcheringinfo', 'foodshelvesguide',
    'gamemechanicinfo-animalhusbandry', 'gamemechanicinfo-foodpreservation')
$codes = @($pages.pageCode)
if (@($codes | Sort-Object -Unique).Count -ne $pages.Count) { throw 'Duplicate handbook page code.' }
foreach ($locale in @('en', 'zh-cn')) {
    $lang = Get-Content -LiteralPath (Join-Path $workspace "assets/vsslssmod/lang/$locale.json") -Raw | ConvertFrom-Json -AsHashtable
    $game = Get-Content -LiteralPath (Join-Path $workspace "assets/game/lang/$locale.json") -Raw | ConvertFrom-Json -AsHashtable
    foreach ($page in $pages) {
        if ($page.categoryCode -ne 'vsslssmod' -or -not $game.ContainsKey('handbook-category-' + $page.categoryCode)) { throw 'Missing native handbook category.' }
        foreach ($field in @('title', 'text')) {
            $reference = $page.$field
            if ($reference -notmatch '^vsslssmod:(.+)$' -or -not $lang.ContainsKey($Matches[1])) { throw "Missing $locale handbook $field : $reference" }
        }
        $body = $lang[$page.text.Substring('vsslssmod:'.Length)]
        if ($body.Length -lt 700) { throw "Incomplete tutorial: $locale / $($page.pageCode)" }
        # The authored subset is XML-compatible and supported by native VTML.
        $xml = [xml]('<root>' + $body.Replace('<br>', '<br/>') + '</root>')
        foreach ($node in $xml.SelectNodes('//*')) {
            if ($node.Name -notin @('root', 'strong', 'br', 'a', 'itemstack')) { throw "Unsupported handbook markup: $($node.Name)" }
        }
        $links = @($xml.SelectNodes('//a') | ForEach-Object {
            $href = $_.GetAttribute('href')
            if (-not $href.StartsWith('handbook://')) { throw "Invalid handbook URL: $href" }
            $href.Substring('handbook://'.Length)
        })
        foreach ($icon in $xml.SelectNodes('//itemstack')) {
            $kind = $icon.GetAttribute('type')
            if ($kind -cnotin @('item', 'block')) { throw "Unsupported handbook icon type: $kind" }
            if ($kind -ceq 'block' -and $icon.InnerText -cmatch '^vsslssmod:timberline-([a-z]+)-north$') {
                $machines = Get-Content -LiteralPath (Join-Path $workspace 'assets/vsslssmod/blocktypes/timberline.json') -Raw | ConvertFrom-Json
                if ($Matches[1] -cnotin $machines.variantgroups[0].states) { throw "Unknown timber machine: $($icon.InnerText)" }
                continue
            }
            $links += "$kind-$($icon.InnerText)"
        }
        foreach ($link in $links) {
            if ($link -cin $codes -or $link -cin $externalPages) { continue }
            if ($link -cmatch '^(block|item)-vsslssmod:(timberframe|timberpart)-([a-z]+)$') {
                $asset = Join-Path $workspace "assets/vsslssmod/$($Matches[1])types/$($Matches[2]).json"
                $definition = Get-Content -LiteralPath $asset -Raw | ConvertFrom-Json
                if ($definition.code -ceq $Matches[2] -and $Matches[3] -cin $definition.variantgroups[0].states) { continue }
                throw "Unknown timber assembly variant: $link"
            }
            if ($link -cmatch '^(block|item)-vsslssmod:([a-z0-9-]+)$') {
                $asset = Join-Path $workspace "assets/vsslssmod/$($Matches[1])types/$($Matches[2]).json"
                if ((Get-Content -LiteralPath $asset -Raw | ConvertFrom-Json).code -ceq $Matches[2]) { continue }
            }
            throw "Broken handbook link: $link"
        }
        if ($page.pageCode -eq 'vsslssmod:start' -and @($codes | Where-Object { $_ -ne 'vsslssmod:start' -and $_ -cnotin $links }).Count -gt 0) { throw 'Overview does not link every chapter.' }
        if ($page.pageCode -ne 'vsslssmod:start' -and 'vsslssmod:start' -cnotin $links) { throw 'Missing overview return link.' }
    }
}
Write-Host "PASS $($pages.Count) native handbook pages: bilingual references, categories, supported markup and chapter links."
