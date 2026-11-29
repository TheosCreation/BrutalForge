# One-time setup after cloning BrutalForge (run Setup.bat in the repository root).
# Checks or installs the prerequisites, clones the plugins repository, installs the Rider
# integration, writes BrutalForge.slnx and builds the engine once. Safe to run again.
# Runs on Windows PowerShell 5.1 and PowerShell 7.
param(
    [switch]$Yes,          # answer yes to every install prompt
    [switch]$SkipPlugins,  # do not clone the BrutalForgePlugins repository into Plugins/
    [switch]$SkipRider,    # do not build or install the Rider plugin
    [switch]$SkipBuild     # do not build the engine at the end
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path.TrimEnd('\')
$pluginsRepository = 'https://github.com/TheosCreation/BrutalForgePlugins.git'
$problems = New-Object System.Collections.Generic.List[string]

function Step([string]$text) { Write-Host ''; Write-Host "== $text" -ForegroundColor Cyan }
function Ok([string]$text) { Write-Host "   $text" -ForegroundColor Green }
function Note([string]$text) { Write-Host "   $text" -ForegroundColor Yellow }
function Confirm([string]$question) {
    if ($Yes) { return $true }
    # No console to answer (CI, redirected input): never install anything implicitly.
    if ([Console]::IsInputRedirected) { Note "$question -> no (non-interactive; use -Yes)"; return $false }
    $answer = Read-Host "   $question [Y/n]"
    return ($answer -eq '' -or $answer -match '^(y|yes)$')
}
# Windows Terminal/PowerShell keep the PATH they started with; pick up what an installer just added.
function Refresh-Path {
    $env:PATH = [Environment]::GetEnvironmentVariable('PATH', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('PATH', 'User')
}
function Winget-Install([string]$id, [string]$name, [string[]]$extra = @()) {
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
        Note "winget is not available. Install $name yourself, then run Setup.bat again."
        $problems.Add("$name is missing"); return $false
    }
    if (-not (Confirm "Install $name with winget?")) { $problems.Add("$name is missing"); return $false }
    & winget install --id $id -e --accept-package-agreements --accept-source-agreements @extra
    if ($LASTEXITCODE -ne 0) { Note "winget could not install $name (exit $LASTEXITCODE)."; $problems.Add("$name is missing"); return $false }
    Refresh-Path
    return $true
}

Write-Host 'BrutalForge setup' -ForegroundColor White
Write-Host "Repository: $root"

Step '.NET 10 SDK'
$hasSdk = $false
if (Get-Command dotnet -ErrorAction SilentlyContinue) { $hasSdk = [bool](& dotnet --list-sdks 2>$null | Where-Object { $_ -match '^10\.' }) }
if (-not $hasSdk) {
    Note '.NET 10 SDK not found.'
    if (Winget-Install 'Microsoft.DotNet.SDK.10' '.NET 10 SDK') { $hasSdk = [bool](& dotnet --list-sdks 2>$null | Where-Object { $_ -match '^10\.' }) }
}
if ($hasSdk) { Ok ((& dotnet --list-sdks | Where-Object { $_ -match '^10\.' } | Select-Object -Last 1)) }

Step 'Git'
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { Note 'Git not found.'; [void](Winget-Install 'Git.Git' 'Git') }
if (Get-Command git -ErrorAction SilentlyContinue) { Ok (& git --version) }

Step 'C++ build tools and CMake (editor gizmo bridge)'
# BrutalForge.Runtime builds a small native ImGuizmo bridge with the Visual Studio 2022 C++ tools and CMake.
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
function Find-CppTools {
    if (-not (Test-Path -LiteralPath $vswhere)) { return $null }
    $vs = & $vswhere -latest -products '*' -version '[17.0,18.0)' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (-not $vs) { return $null }
    $cmake = (Get-Command cmake.exe -ErrorAction SilentlyContinue).Source
    if (-not $cmake) { $cmake = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find '**/CMake/bin/cmake.exe' | Select-Object -First 1 }
    if (-not $cmake) { return $null }
    return $vs
}
$cpp = Find-CppTools
if (-not $cpp) {
    Note 'Visual Studio 2022 C++ build tools with CMake were not found (several GB).'
    if (Winget-Install 'Microsoft.VisualStudio.2022.BuildTools' 'Visual Studio 2022 Build Tools (C++ and CMake)' @('--override', '--passive --wait --add Microsoft.VisualStudio.Workload.VCTools --add Microsoft.VisualStudio.Component.VC.CMake.Project --includeRecommended')) {
        $cpp = Find-CppTools
    }
}
if ($cpp) { Ok $cpp }

Step 'Plugins'
$plugins = Join-Path $root 'Plugins'
if (Test-Path -LiteralPath (Join-Path $plugins '.git')) {
    Ok 'Plugins/ is already a clone of the plugins repository.'
} elseif ($SkipPlugins) {
    Note 'Skipped (-SkipPlugins).'
} elseif ((Test-Path -LiteralPath $plugins) -and (Get-ChildItem -LiteralPath $plugins -Force | Select-Object -First 1)) {
    Note 'Plugins/ exists and is not empty, so it was left alone.'
} elseif (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    $problems.Add('Plugins were not cloned (Git is missing)')
} elseif (Confirm "Clone the plugins repository ($pluginsRepository) into Plugins/?") {
    & git clone $pluginsRepository $plugins
    if ($LASTEXITCODE -eq 0) { Ok 'Cloned into Plugins/.' } else { $problems.Add('Cloning the plugins repository failed') }
}

Step 'Rider integration (New BrutalForge Game / New BrutalForge Plugin)'
# Newest Rider 2026.3+ install that has its bundled Java compiler (used to build the plugin).
function Find-Rider {
    $homes = New-Object System.Collections.Generic.List[string]
    Get-ChildItem -Path (Join-Path $env:LOCALAPPDATA 'JetBrains') -Filter '.home' -Recurse -Depth 1 -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.Directory.Name -like 'Rider*' } | ForEach-Object { $homes.Add((Get-Content -LiteralPath $_.FullName -Raw).Trim()) }
    foreach ($pattern in @((Join-Path $env:LOCALAPPDATA 'Programs\Rider*'), (Join-Path $env:ProgramFiles 'JetBrains\JetBrains Rider*'))) {
        Get-ChildItem -Path $pattern -Directory -ErrorAction SilentlyContinue | ForEach-Object { $homes.Add($_.FullName) }
    }
    Get-ChildItem -Path (Join-Path $env:LOCALAPPDATA 'JetBrains\Toolbox\apps') -Filter 'product-info.json' -Recurse -Depth 4 -ErrorAction SilentlyContinue |
        ForEach-Object { $homes.Add($_.DirectoryName) }
    $found = foreach ($candidate in ($homes | Select-Object -Unique)) {
        $info = Join-Path $candidate 'product-info.json'
        if (-not (Test-Path -LiteralPath $info) -or -not (Test-Path -LiteralPath (Join-Path $candidate 'jbr\bin\javac.exe'))) { continue }
        $product = Get-Content -LiteralPath $info -Raw | ConvertFrom-Json
        if ($product.productCode -ne 'RD') { continue }
        $build = [double](($product.buildNumber -split '\.')[0])
        if ($build -ge 263) { [pscustomobject]@{ Home = $candidate; Build = $product.buildNumber; Version = $product.version } }
    }
    return $found | Sort-Object { [version](($_.Build -split '\.' | Select-Object -First 3) -join '.') } | Select-Object -Last 1
}
if ($SkipRider) {
    Note 'Skipped (-SkipRider).'
} else {
    $rider = Find-Rider
    if (-not $rider) {
        Note 'Rider 2026.3 or later was not found. Install it from https://www.jetbrains.com/rider/ and run Setup.bat again.'
        $problems.Add('Rider plugin not installed (Rider 2026.3+ not found)')
    } elseif (Get-Process -Name rider64 -ErrorAction SilentlyContinue) {
        Note "Rider $($rider.Version) is running and locks its plugins. Close Rider and run Setup.bat again to install the plugin."
        $problems.Add('Rider plugin not installed (close Rider and rerun)')
    } else {
        try {
            & (Join-Path $PSScriptRoot 'Build-RiderPlugin.ps1') -RiderHome $rider.Home -Install
            Ok "Installed for Rider $($rider.Version)."
        } catch { Note $_.Exception.Message; $problems.Add('Rider plugin build failed') }
    }
}

Step 'Solution'
& (Join-Path $PSScriptRoot 'Update-Workspace.ps1')

if (-not $SkipBuild -and $hasSdk) {
    Step 'First build (restores packages and builds the editor)'
    & dotnet build (Join-Path $root 'Engine\BrutalForge.Editor\BrutalForge.Editor.csproj') -nologo -v minimal
    if ($LASTEXITCODE -eq 0) { Ok 'Engine and editor built.' } else { $problems.Add('The engine build failed; see the output above') }
}

Write-Host ''
if ($problems.Count -eq 0) {
    Write-Host 'Setup complete. Open BrutalForge.slnx in Rider.' -ForegroundColor Green
} else {
    Write-Host 'Setup finished with problems:' -ForegroundColor Yellow
    foreach ($problem in $problems) { Write-Host "  - $problem" -ForegroundColor Yellow }
    Write-Host 'Fix them and run Setup.bat again; finished steps are skipped.' -ForegroundColor Yellow
    exit 1
}
