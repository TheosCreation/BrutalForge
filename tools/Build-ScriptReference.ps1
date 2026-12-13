# Builds the BrutalForge Documentation website (home, User Manual from README.md, Script Reference
# from the runtime's XML documentation comments) into .build/ScriptReference.
#
# Usage:
#   tools/Build-ScriptReference.ps1                    # current checkout, version from git describe
#   tools/Build-ScriptReference.ps1 -Ref v0.3.0        # docs for an older tag, built in a temporary worktree
# The generator always comes from this checkout, so older releases get the current page design.
param(
    [string]$Configuration = "ScriptDocs",
    [string]$Out = ".build/ScriptReference",
    [string]$Ref = "",
    [string]$Version = ""
)
$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Set-Location $root

function Invoke-Checked([string]$what) {
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit $LASTEXITCODE)." }
}

$source = $root
$worktree = ""
if ($Ref) {
    $worktree = Join-Path $root (".build/ScriptReferenceSource/" + ($Ref -replace '[^A-Za-z0-9._-]', '_'))
    if (Test-Path $worktree) { git worktree remove --force $worktree 2>$null; Remove-Item -Recurse -Force $worktree -ErrorAction SilentlyContinue }
    git worktree prune
    git worktree add --force --detach $worktree $Ref
    Invoke-Checked "git worktree add $Ref"
    $source = $worktree
}
if (-not $Version) {
    $Version = if ($Ref) { $Ref } else { (git describe --tags 2>$null) }
    if (-not $Version) { $Version = "dev" }
}

try {
    $runtime = Join-Path $source "Engine/BrutalForge.Runtime/BrutalForge.Runtime.csproj"
    # Reflection needs the full dependency graph next to the assembly, so publish (which copies package dlls).
    dotnet publish $runtime -c $Configuration -v quiet
    Invoke-Checked "Engine runtime publish"
    dotnet build tools/ScriptReference/ScriptReference.csproj -c $Configuration -v quiet
    Invoke-Checked "Documentation generator build"

    $engineDll = Join-Path $source ".build/bin/BrutalForge.Runtime/$Configuration/net10.0/publish/BrutalForge.Runtime.dll"
    $toolDll = ".build/bin/ScriptReference/$Configuration/net10.0/ScriptReference.dll"
    foreach ($path in $engineDll, $toolDll) {
        if (-not (Test-Path $path)) { throw "Expected build output missing: $path" }
    }
    $icon = Join-Path $source "Engine/BrutalForge.Runtime/Branding/engine-icon.png"
    if (-not (Test-Path $icon)) { $icon = Join-Path $root "Engine/BrutalForge.Runtime/Branding/engine-icon.png" }
    dotnet $toolDll --out $Out --version $Version --icon $icon --manual (Join-Path $source "README.md") $engineDll
    Invoke-Checked "Documentation generation"
    Write-Host "Open $Out/index.html to browse the documentation ($Version)."
} finally {
    if ($worktree) {
        Set-Location $root
        git worktree remove --force $worktree 2>$null
        git worktree prune
    }
}
