# Copies a built documentation site (tools/Build-ScriptReference.ps1) into the website checkout.
#
#   <Site>/<Version>/   every release, kept so readers can switch versions
#   <Site>/             a copy of the newest stable release (keeps old deep links working)
#   <Site>/versions.json  {"latest": "...", "versions": [...]} for the version switcher
#
# Usage: tools/Publish-ScriptReference.ps1 -Site ../website/brutalforge/docs -Version v0.4.0 [-Source .build/ScriptReference]
param(
    [Parameter(Mandatory)][string]$Site,
    [Parameter(Mandatory)][string]$Version,
    [string]$Source = ".build/ScriptReference"
)
$ErrorActionPreference = "Stop"
$versionPattern = '^v\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$'
if ($Version -notmatch $versionPattern) { throw "Version '$Version' is not a release tag such as v0.4.0." }
if (-not (Test-Path (Join-Path $Source "index.html"))) { throw "No built documentation in $Source." }
New-Item -ItemType Directory -Force -Path $Site | Out-Null

function Get-SortKey([string]$tag) {
    $core, $pre = $tag.TrimStart('v').Split('-', 2)
    $numbers = $core.Split('.') | ForEach-Object { [int]$_ }
    # Stable releases sort after their own previews.
    [pscustomobject]@{ Tag = $tag; Major = $numbers[0]; Minor = $numbers[1]; Patch = $numbers[2]; Stable = [int](-not $pre); Pre = "$pre" }
}

# 1. This version's folder.
$target = Join-Path $Site $Version
if (Test-Path $target) { Remove-Item -Recurse -Force $target }
New-Item -ItemType Directory -Path $target | Out-Null
Copy-Item -Path (Join-Path $Source "*") -Destination $target -Recurse

# 2. Every published version, newest first.
$versions = Get-ChildItem -Directory $Site | Where-Object { $_.Name -match $versionPattern } |
    ForEach-Object { Get-SortKey $_.Name } |
    Sort-Object Major, Minor, Patch, Stable, Pre -Descending
$latest = ($versions | Where-Object Stable | Select-Object -First 1).Tag
if (-not $latest) { $latest = $versions[0].Tag }

# 3. The docs root mirrors the latest stable release.
if ($latest -eq $Version) {
    Get-ChildItem $Site | Where-Object { -not ($_.PSIsContainer -and $_.Name -match $versionPattern) } | Remove-Item -Recurse -Force
    Copy-Item -Path (Join-Path $Source "*") -Destination $Site -Recurse
}

[ordered]@{ latest = $latest; versions = @($versions.Tag) } | ConvertTo-Json -Compress |
    Set-Content -NoNewline -Encoding utf8NoBOM (Join-Path $Site "versions.json")
Write-Host "Published $Version to $target (latest: $latest; versions: $($versions.Tag -join ', '))."
