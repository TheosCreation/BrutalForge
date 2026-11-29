# Writes BrutalForge.slnx: the engine solution (BrutalForge.Engine.slnx) plus every project in the optional
# Plugins/ (BrutalForgePlugins repository) and Games/ checkouts, grouped by plugin and by game.
# The file is generated and ignored by Git; BrutalForge.Engine.slnx is the tracked engine-only solution.
# Run it after cloning Plugins/ or Games/, or after adding projects outside Rider's New Game / New Plugin actions.
# Usage: tools/Update-Workspace.ps1
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path.TrimEnd('\')
$output = Join-Path $root 'BrutalForge.slnx'

function Get-Projects([string]$folder) {
    if (-not (Test-Path -LiteralPath $folder)) { return @() }
    Get-ChildItem -LiteralPath $folder -Recurse -Filter *.csproj -File |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj|\.build|artifacts|Templates|Packages)[\\/]' } |
        # Substring rather than Path.GetRelativePath, which Windows PowerShell 5.1 (.NET Framework) lacks.
        ForEach-Object { $_.FullName.Substring($root.Length + 1).Replace('\', '/') } |
        Sort-Object
}

# Solution folder -> projects. The engine part comes from BrutalForge.Engine.slnx so both stay in step.
$folders = [ordered]@{}
foreach ($folder in ([xml](Get-Content -LiteralPath (Join-Path $root 'BrutalForge.Engine.slnx') -Raw)).Solution.Folder) {
    $folders[$folder.Name] = @($folder.Project | Where-Object { $_ } | ForEach-Object { $_.Path })
}
# Plugins/<Area>/... -> /Plugins/<Area>/ ; Games/<Game>/... -> /Games/<Game>/
foreach ($group in 'Plugins', 'Games') {
    foreach ($project in Get-Projects (Join-Path $root $group)) {
        $area = $project.Split('/')[1]
        $name = "/$group/$area/"
        if (-not $folders.Contains($name)) { $folders[$name] = @() }
        $folders[$name] += $project
    }
}

$lines = [Collections.Generic.List[string]]::new()
$lines.Add('<Solution>')
foreach ($name in $folders.Keys) {
    $projects = @($folders[$name])
    if ($projects.Count -eq 0) { continue }
    $lines.Add("  <Folder Name=`"$name`">")
    foreach ($project in $projects) { $lines.Add("    <Project Path=`"$([Security.SecurityElement]::Escape($project))`" />") }
    $lines.Add('  </Folder>')
}
$lines.Add('</Solution>')
$text = ($lines -join "`r`n") + "`r`n"
# Leave the file untouched when nothing changed, so Rider does not reload the solution.
if (-not (Test-Path -LiteralPath $output) -or [IO.File]::ReadAllText($output) -ne $text) {
    [IO.File]::WriteAllText($output, $text, [Text.UTF8Encoding]::new($false))
    Write-Host "Updated $output"
} else { Write-Host "$output is up to date." }
$count = ($folders.Values | ForEach-Object { $_ } | Measure-Object).Count
Write-Host "$count projects: open BrutalForge.slnx in Rider."
